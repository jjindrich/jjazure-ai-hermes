namespace Trip;

public sealed class TripWorker(ITripStore store, ITripRunner runner, ILogger<TripWorker> logger,
    TripSignal? signal = null, TripWorkerStatus? status = null) : BackgroundService
{
    public const int MaxAttempts = 3;
    public static readonly TimeSpan MinIdleDelay = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan MaxIdleDelay = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan RetryDelayUnit = TimeSpan.FromSeconds(60);
    public TripWorkerStatus Status { get; } = status ?? new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Back off idle queue polling (3 s -> 30 s) to cut transactions; local submissions wake the loop.
        var idle = MinIdleDelay;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await ProcessNextAsync(stoppingToken)) { idle = MinIdleDelay; continue; }
                var woken = signal is null
                    ? await Task.Delay(idle, stoppingToken).ContinueWith(_ => false, TaskScheduler.Default)
                    : await signal.WaitAsync(idle, stoppingToken);
                stoppingToken.ThrowIfCancellationRequested();
                idle = woken ? MinIdleDelay : TimeSpan.FromTicks(Math.Min(idle.Ticks * 2, MaxIdleDelay.Ticks));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Trip worker poll failed.");
                try { await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    public async Task<bool> ProcessNextAsync(CancellationToken token)
    {
        Status.Polled();
        var lease = await store.ReceiveAsync(token);
        if (lease is null) return false;
        var job = await store.GetAsync(lease.Job.Id, token);
        if (job is null || job.Status is "completed" or "failed")
        {
            await store.DeleteAsync(lease, token);
            return true;
        }
        if (lease.DequeueCount > MaxAttempts)
        {
            await store.UpdateAsync(job.Id, "failed", null,
                "Zpracovani bylo opakovane preruseno. Pozadavek prosim zadejte znovu.", null, token);
            await store.DeleteAsync(lease, token);
            Status.JobFailed();
            return true;
        }
        using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var heartbeatCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var events = new List<TripDebugEvent>(job.DebugEvents ?? []);
        Status.ActiveJob = job.Id;
        AddEvent(lease.DequeueCount > 1
            ? $"Worker prevzal pozadavek (pokus {lease.DequeueCount} z {MaxAttempts}); spousti Hermes."
            : "Worker prevzal pozadavek; spousti Hermes.");
        await store.UpdateAsync(job.Id, "running", null, null, "Hermes pripravuje plan.", token, events);
        var heartbeat = RenewAsync();
        var terminalSaved = false;
        TimeSpan? retryDelay = null;
        try
        {
            var result = await runner.RunAsync(job.Id, lease.Job.RequestText,
                p =>
                {
                    AddEvent(p);
                    return store.UpdateAsync(job.Id, "running", null, null, p, runCancellation.Token, events);
                },
                runCancellation.Token);
            var blob = await store.SaveResultAsync(job.Id, result, runCancellation.Token);
            AddEvent("Zpracovani dokonceno; vysledek ulozen do Blob Storage.");
            await store.UpdateAsync(job.Id, "completed", blob, null, "Plan je hotovy.", runCancellation.Token, events);
            terminalSaved = true;
            Status.JobCompleted();
            logger.LogInformation("Trip {JobId} completed; {Characters} characters.", job.Id, result.Length);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            logger.LogWarning("Trip {JobId} interrupted by shutdown; queue message retained.", job.Id);
            throw;
        }
        catch (Exception ex)
        {
            if (lease.DequeueCount < MaxAttempts)
            {
                // Transient provider/network failures (429, timeouts) usually succeed on a later attempt.
                retryDelay = RetryDelayUnit * lease.DequeueCount;
                logger.LogWarning(ex, "Trip {JobId} attempt {Attempt} failed; retrying in {Delay}.",
                    job.Id, lease.DequeueCount, retryDelay);
                AddEvent($"Pokus {lease.DequeueCount} z {MaxAttempts} selhal; opakuji za {retryDelay.Value.TotalSeconds:0} s.");
                await store.UpdateAsync(job.Id, "queued", null, null, "Pozadavek ceka na dalsi pokus.", token, events);
                Status.JobRetried();
            }
            else
            {
                logger.LogError(ex, "Trip {JobId} failed after {Attempts} attempts.", job.Id, lease.DequeueCount);
                var error = ex is OperationCanceledException or TimeoutException
                    ? "Zpracovani prekrocilo casovy limit nebo spojeni s Hermes neodpovida."
                    : "Hermes nedokoncil plan. Zkontrolujte pripojeni modelu; spravce ma podrobnosti v logu.";
                AddEvent("Zpracovani selhalo. Podrobnosti ma spravce v logu.");
                await store.UpdateAsync(job.Id, "failed", null, error, "Zpracovani selhalo.", token, events);
                terminalSaved = true;
                Status.JobFailed();
            }
        }
        finally
        {
            await heartbeatCancellation.CancelAsync();
            await heartbeat;
            Status.ActiveJob = null;
            if (terminalSaved) await store.DeleteAsync(lease, token);
            else if (retryDelay is { } delay)
            {
                try { await store.DelayAsync(lease, delay, token); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // The lease may be lost; the message still reappears after its visibility timeout.
                    logger.LogWarning(ex, "Could not delay retry for trip {JobId}.", job.Id);
                }
            }
        }
        return true;

        void AddEvent(string message)
        {
            events.Add(new(DateTimeOffset.UtcNow, message));
            if (events.Count > 100) events.RemoveAt(0);
        }

        async Task RenewAsync()
        {
            try
            {
                while (true)
                {
                    await Task.Delay(TimeSpan.FromMinutes(1), heartbeatCancellation.Token);
                    lease = await store.RenewAsync(lease, heartbeatCancellation.Token);
                }
            }
            catch (OperationCanceledException) when (heartbeatCancellation.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogError(ex, "Queue lease renewal failed for trip {JobId}.", job.Id);
                await runCancellation.CancelAsync();
            }
        }
    }
}