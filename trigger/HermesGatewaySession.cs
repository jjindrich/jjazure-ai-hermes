using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace JJai.EmailTrigger;

internal static class HermesGatewaySession
{
    // Hermes authenticates native clients through its existing same-user gateway ticket.
    private const string CreateScript = """
        import asyncio, json, sys
        from hermes_cli.gateway_client import connect_gateway

        async def main():
            params = json.load(sys.stdin)
            async with connect_gateway() as client:
                session = await client.rpc("session.create", **params)
                await client.rpc("session.detach", session_id=session["session_id"],
                                 subscription_id=session["subscription_id"])
                print(json.dumps({"session_id": session["session_id"]}))

        asyncio.run(asyncio.wait_for(main(), timeout=25))
        """;

    public static string Create(TriggerOptions options)
    {
        var binDirectory = Path.GetDirectoryName(options.HermesBin);
        if (string.IsNullOrEmpty(binDirectory))
            throw new InvalidOperationException("JJAI_HERMES_BIN must name the Hermes virtualenv executable.");

        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(binDirectory, "python"),
            WorkingDirectory = options.Workspace,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-I");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(CreateScript);
        psi.Environment["HOME"] = options.HermesHome;
        psi.Environment["HERMES_HOME"] = options.HermesHome;

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start the native Hermes session client.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.StandardInput.Write(JsonSerializer.Serialize(new
        {
            request_id = "jjai-email-" + Guid.NewGuid().ToString("N"),
            source = "cli",
            cwd = options.Workspace,
        }));
        process.StandardInput.Close();
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw new TimeoutException("Native Hermes session creation timed out; no automatic retry was made.");
        }

        var output = stdout.GetAwaiter().GetResult();
        var error = stderr.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Native Hermes session creation failed: {error.Trim()}");

        using var result = JsonDocument.Parse(output);
        var sessionId = result.RootElement.GetProperty("session_id").GetString();
        return !string.IsNullOrWhiteSpace(sessionId)
            ? sessionId
            : throw new InvalidOperationException("Native Hermes session creation returned no session ID.");
    }
}
