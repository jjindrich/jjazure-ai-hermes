"""Thin Hermes plugin adapter for JJai workspace tools (logic lives in C# /opt/jjai/jjai-email-trigger)."""

import json
import os
import subprocess

TOOLSET = "jjai_workspace"
MCP_SERVER = "jjai_pdf"
TRIGGER_BIN = os.environ.get("JJAI_TRIGGER_BIN", "/opt/jjai/jjai-email-trigger")

CREATE_SCHEMA = {
    "name": "workspace_create_pdf",
    "description": (
        "Create a PDF working file in JJai's persistent workspace from simple Markdown (headings, paragraphs, "
        "- bullets, 1. numbered items, | pipe | tables |, **bold**, *italic*, [links](https://...)). Czech "
        "diacritics are supported. The tool adds the JJai attribution footer and the closing JJai signature, "
        "so do not add your own. Returns the workspace path to pass to send_file_to_onedrive."),
    "parameters": {
        "type": "object",
        "properties": {
            "filename": {"type": "string", "description": "Plain file name, e.g. svatky-2027.pdf (.pdf is added if missing)."},
            "title": {"type": "string", "description": "Document title printed at the top."},
            "content": {"type": "string", "description": "Document body in simple Markdown."},
            "language": {"type": "string", "enum": ["cs", "en"], "description": "Footer language (default cs)."},
            "overwrite": {"type": "boolean", "description": "Replace an existing workspace file of the same name (default false)."},
        },
        "required": ["filename", "title", "content"],
    },
}

LIST_SCHEMA = {
    "name": "workspace_list_files",
    "description": "List JJai's working files in the persistent workspace (path relative to the workspace, size, modification time).",
    "parameters": {"type": "object", "properties": {}},
}

SEND_SCHEMA = {
    "name": "send_file_to_onedrive",
    "description": (
        "Send a PDF from JJai's workspace to an approved folder of the owner's OneDrive through the OneDrive "
        "connector. Only call it when the user asked for this upload (or approved it). Existing OneDrive files "
        "are never overwritten. After success, tell the user that JJai saved the file, give the returned "
        "webUrl and sign the message as JJai."),
    "parameters": {
        "type": "object",
        "properties": {
            "path": {"type": "string", "description": "Workspace path of the PDF, as returned by workspace_create_pdf or workspace_list_files."},
            "folder": {"type": "string", "description": "Approved OneDrive folder alias, e.g. elektrina (diacritics and case are normalized)."},
            "filename": {"type": "string", "description": "Optional new file name in OneDrive; defaults to the workspace file name."},
        },
        "required": ["path", "folder"],
    },
}

APPEND_EXCEL_SCHEMA = {
    "name": "append_electricity_excel",
    "description": (
        "Append one extracted electricity invoice row (billing period, amount in CZK, electricity consumption in kWh) "
        "to an Excel (.xlsx) workbook in an approved OneDrive folder through the OneDrive connector. Creates the "
        "workbook with Czech headers if missing, or appends a row to the existing file without losing existing rows. "
        "Duplicate invoice rows are skipped automatically. After success, tell the user that JJai updated the Excel, "
        "include the returned webUrl and sign as JJai."),
    "parameters": {
        "type": "object",
        "properties": {
            "folder": {"type": "string", "description": "Approved OneDrive folder alias, e.g. elektrina."},
            "period": {"type": "string", "description": "Billing time period from the invoice, e.g. '01.11.2026 – 30.11.2026'."},
            "amount": {"type": "number", "description": "Total billed amount in CZK (number, e.g. 4900.80)."},
            "consumptionKwh": {"type": "number", "description": "Total electricity consumption in kWh (number; convert MWh to kWh: 1 MWh = 1000 kWh)."},
            "filename": {"type": "string", "description": "Optional Excel file name ending in .xlsx (default 'faktury-elektrina.xlsx')."},
            "supplier": {"type": "string", "description": "Optional supplier name, e.g. 'Pražská plynárenská, a.s.'."},
            "invoiceNumber": {"type": "string", "description": "Optional invoice number / variable symbol."},
            "dueDate": {"type": "string", "description": "Optional payment due date, e.g. '29.12.2026'."},
            "pdfFilename": {"type": "string", "description": "Optional archived PDF file name on OneDrive."},
        },
        "required": ["folder", "period", "amount", "consumptionKwh"],
    },
}


def _json(payload: dict) -> str:
    return json.dumps(payload, ensure_ascii=False)


def _err(message: str, **extra) -> str:
    return _json({"success": False, "error": message, **extra})


def _parse(value):
    if isinstance(value, str):
        try:
            return json.loads(value)
        except ValueError:
            return value
    if isinstance(value, dict) and isinstance(value.get("content"), list):
        texts = [item.get("text") for item in value["content"] if isinstance(item, dict) and item.get("text")]
        if len(texts) == 1:
            return _parse(texts[0])
    return value


def _run_cli(command: str, args: dict | None = None) -> tuple[str, dict | None]:
    env = os.environ.copy()
    home = env.get("HERMES_HOME", "/opt/data")
    env.setdefault("DOTNET_BUNDLE_EXTRACT_BASE_DIR", os.path.join(home, ".dotnet-extract"))
    try:
        proc = subprocess.run(
            [TRIGGER_BIN, command],
            input=_json(args or {}),
            capture_output=True,
            text=True,
            timeout=120,
            env=env,
        )
    except Exception as exc:
        err = _err(f"JJai C# helper failed: {type(exc).__name__}: {exc}")
        return err, None
    out = (proc.stdout or "").strip()
    if proc.returncode != 0 or not out:
        detail = (proc.stderr or out or f"exit {proc.returncode}").strip()
        return _err(f"JJai C# helper error: {detail[:300]}"), None
    try:
        return out, json.loads(out)
    except ValueError:
        return _err(f"Invalid helper response: {out[:200]}"), None


def _call_onedrive(call_mcp, tool: str, arguments: dict, fail_msg: str, extra: dict, success_key: str, instructions: str) -> str:
    try:
        result = call_mcp(MCP_SERVER, tool, arguments, timeout=180)
    except PermissionError as exc:
        return _err(f"the OneDrive connector is not allowed for this plugin: {exc}")
    except Exception as exc:
        return _err(f"the OneDrive connector call failed: {type(exc).__name__}: {exc}")
    if not result.get("ok"):
        return _err(fail_msg, detail=_parse(result.get("error")), **extra)
    return _json({"success": True, success_key: _parse(result.get("result")), **extra, "instructions": instructions})


def create_pdf(args: dict, **_kwargs) -> str:
    return _run_cli("workspace-create-pdf", args)[0]


def list_files(_args: dict, **_kwargs) -> str:
    return _run_cli("workspace-list-files")[0]


def make_send(call_mcp):
    def send(args: dict, **_kwargs) -> str:
        raw, data = _run_cli("workspace-prepare-upload", args)
        if not data or not data.get("success"):
            return raw
        return _call_onedrive(
            call_mcp, "upload_pdf", data["arguments"], "OneDrive upload failed",
            {"folder": data["folder"], "filename": data["filename"], "source": data["source"]},
            "uploaded", "Tell the user that JJai saved the file, include webUrl and sign as JJai.")
    return send


def make_append_excel(call_mcp):
    def append_excel(args: dict, **_kwargs) -> str:
        raw, data = _run_cli("workspace-validate-excel", args)
        if not data or not data.get("success"):
            return raw
        return _call_onedrive(
            call_mcp, "append_electricity_excel", data["arguments"], "OneDrive Excel append failed",
            {"folder": data["folder"], "filename": data["filename"]},
            "excel", "Tell the user that JJai updated the Excel workbook on OneDrive, include webUrl and sign as JJai.")
    return append_excel


def register(ctx) -> None:
    ctx.register_tool(name="workspace_create_pdf", toolset=TOOLSET, schema=CREATE_SCHEMA, handler=create_pdf,
                      description=CREATE_SCHEMA["description"], emoji="📄")
    ctx.register_tool(name="workspace_list_files", toolset=TOOLSET, schema=LIST_SCHEMA, handler=list_files,
                      description=LIST_SCHEMA["description"], emoji="🗂️")
    ctx.register_tool(name="send_file_to_onedrive", toolset=TOOLSET, schema=SEND_SCHEMA,
                      handler=make_send(ctx.call_mcp), description=SEND_SCHEMA["description"], emoji="☁️")
    ctx.register_tool(name="append_electricity_excel", toolset=TOOLSET, schema=APPEND_EXCEL_SCHEMA,
                      handler=make_append_excel(ctx.call_mcp), description=APPEND_EXCEL_SCHEMA["description"], emoji="📊")
