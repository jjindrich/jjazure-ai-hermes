"""JJai working files: signed PDFs in the Hermes workspace, sent to OneDrive through the jjai_pdf MCP connector.

The model never handles base64: ``send_file_to_onedrive`` reads the file from the workspace and calls the
connector's ``upload_pdf`` itself. The connector is reached through ``ctx.call_mcp``, which needs
``plugins.entries.jjai-workspace.mcp_allowlist: [jjai_pdf]`` (start.sh manages it).
"""

import base64
import json
import os
import re
import unicodedata
from datetime import datetime, timezone
from pathlib import Path
from xml.sax.saxutils import escape

TOOLSET = "jjai_workspace"
MCP_SERVER = "jjai_pdf"
MAX_PDF_BYTES = 4 * 1024 * 1024
MAX_CONTENT_CHARS = 200_000
FONT_DIR = Path("/usr/share/fonts/truetype/dejavu")
SIGNATURE = "JJai"
CREDITS = {"cs": ("Vytvořil asistent JJai", "Strana"), "en": ("Created by assistant JJai", "Page")}
_BAD_NAME = re.compile(r'["*:<>?/\\|\x00-\x1f\x7f]')
_TABLE_RULE = re.compile(r"^\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?$")


def _hermes_home() -> Path:
    try:
        from hermes_constants import get_hermes_home
        return Path(get_hermes_home())
    except Exception:
        return Path(os.environ.get("HERMES_HOME") or "/opt/data")


def workspace() -> Path:
    root = _hermes_home() / "workspace"
    root.mkdir(mode=0o700, parents=True, exist_ok=True)
    return root.resolve()


def _ok(**data) -> str:
    return json.dumps({"success": True, **data}, ensure_ascii=False)


def _err(message: str, **data) -> str:
    return json.dumps({"success": False, "error": message, **data}, ensure_ascii=False)


def pdf_name(value) -> str:
    """A plain OneDrive-safe file name ending in .pdf (the backend applies the same rules)."""
    name = str(value or "").strip()
    if name and not name.lower().endswith(".pdf"):
        name += ".pdf"
    if not 4 < len(name) <= 150 or name.startswith(".") or _BAD_NAME.search(name):
        raise ValueError('invalid filename: use a plain name ending in .pdf, at most 150 characters, '
                         'without a folder path or any of " * : < > ? / \\ |')
    return name


def folder_alias(value) -> str:
    """Approved folder aliases are lowercase ASCII, so "Elektřina" becomes "elektrina"."""
    text = unicodedata.normalize("NFKD", str(value or "")).encode("ascii", "ignore").decode()
    alias = re.sub(r"[^a-z0-9-]+", "-", text.strip().lower()).strip("-")
    if not re.fullmatch(r"[a-z][a-z0-9-]{0,39}", alias):
        raise ValueError("folder is required: an approved OneDrive folder alias such as elektrina")
    return alias


def resolve_in_workspace(value) -> Path:
    raw = str(value or "").strip()
    if not raw:
        raise ValueError("path is required")
    root = workspace()
    candidate = Path(raw)
    if not candidate.is_absolute():
        candidate = root / candidate
    resolved = candidate.resolve()
    if resolved != root and root not in resolved.parents:
        raise ValueError(f"path must be inside the workspace {root}")
    return resolved


# ---------------------------------------------------------------------------------------------- PDF rendering


def _fonts() -> tuple[str, str]:
    from reportlab.lib.fonts import addMapping
    from reportlab.pdfbase import pdfmetrics
    from reportlab.pdfbase.ttfonts import TTFont

    if "JJaiSans" not in pdfmetrics.getRegisteredFontNames():
        regular, bold = FONT_DIR / "DejaVuSans.ttf", FONT_DIR / "DejaVuSans-Bold.ttf"
        if not (regular.is_file() and bold.is_file()):
            raise RuntimeError(f"DejaVu fonts are missing in {FONT_DIR}")
        oblique = FONT_DIR / "DejaVuSans-Oblique.ttf"
        bold_oblique = FONT_DIR / "DejaVuSans-BoldOblique.ttf"
        pdfmetrics.registerFont(TTFont("JJaiSans", str(regular)))
        pdfmetrics.registerFont(TTFont("JJaiSans-Bold", str(bold)))
        pdfmetrics.registerFont(TTFont("JJaiSans-Oblique", str(oblique if oblique.is_file() else regular)))
        pdfmetrics.registerFont(TTFont("JJaiSans-BoldOblique",
                                       str(bold_oblique if bold_oblique.is_file() else bold)))
        addMapping("JJaiSans", 0, 0, "JJaiSans")
        addMapping("JJaiSans", 1, 0, "JJaiSans-Bold")
        addMapping("JJaiSans", 0, 1, "JJaiSans-Oblique")
        addMapping("JJaiSans", 1, 1, "JJaiSans-BoldOblique")
    return "JJaiSans", "JJaiSans-Bold"


def _inline(text: str) -> str:
    text = escape(text.strip())
    text = re.sub(r"\[([^\]]+)\]\((https?://[^)\s]+)\)", r'<link href="\2" color="blue">\1</link>', text)
    text = re.sub(r"\*\*(.+?)\*\*|__(.+?)__", lambda m: f"<b>{m.group(1) or m.group(2)}</b>", text)
    text = re.sub(r"(?<![\w*])\*(?!\s)(.+?)(?<!\s)\*(?![\w*])", r"<i>\1</i>", text)
    return re.sub(r"`([^`]+)`", r"\1", text)


def _cells(line: str) -> list[str]:
    return [cell.strip() for cell in line.strip().strip("|").split("|")]


def _flowables(content: str, styles: dict, width: float) -> list:
    from reportlab.lib import colors
    from reportlab.platypus import HRFlowable, Paragraph, Spacer, Table, TableStyle

    story: list = []
    lines = content.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    paragraph: list[str] = []

    def flush() -> None:
        if paragraph:
            story.append(Paragraph("<br/>".join(_inline(part) for part in paragraph), styles["body"]))
            paragraph.clear()

    i = 0
    while i < len(lines):
        line = lines[i].rstrip()
        stripped = line.strip()
        if not stripped:
            flush()
        elif stripped.startswith("|"):
            flush()
            block = []
            while i < len(lines) and lines[i].strip().startswith("|"):
                block.append(lines[i].strip())
                i += 1
            header = len(block) > 1 and bool(_TABLE_RULE.match(block[1]))
            rows = [_cells(row) for row in block if not _TABLE_RULE.match(row)]
            columns = max(len(row) for row in rows)
            data = [[Paragraph(_inline(cell), styles["th" if header and r == 0 else "cell"])
                     for cell in row + [""] * (columns - len(row))] for r, row in enumerate(rows)]
            table = Table(data, colWidths=[width / columns] * columns, repeatRows=1 if header else 0)
            commands = [("GRID", (0, 0), (-1, -1), 0.4, colors.HexColor("#9aa5b1")),
                        ("VALIGN", (0, 0), (-1, -1), "TOP")]
            if header:
                commands.append(("BACKGROUND", (0, 0), (-1, 0), colors.HexColor("#e4e9ef")))
            table.setStyle(TableStyle(commands))
            story += [table, Spacer(1, 6)]
            continue
        elif re.fullmatch(r"(-{3,}|\*{3,}|_{3,})", stripped):
            flush()
            story.append(HRFlowable(width="100%", thickness=0.5, color=colors.grey, spaceBefore=4, spaceAfter=6))
        elif (heading := re.match(r"(#{1,4})\s+(.*)", stripped)):
            flush()
            story.append(Paragraph(_inline(heading.group(2)), styles[f"h{min(len(heading.group(1)), 3)}"]))
        elif (bullet := re.match(r"[-*•+]\s+(.*)", stripped)):
            flush()
            story.append(Paragraph(_inline(bullet.group(1)), styles["bullet"], bulletText="•"))
        elif (number := re.match(r"(\d{1,3}[.)])\s+(.*)", stripped)):
            flush()
            story.append(Paragraph(_inline(number.group(2)), styles["bullet"], bulletText=number.group(1)))
        else:
            paragraph.append(stripped)
        i += 1
    flush()
    return story


def build_pdf(target: Path, title: str, content: str, language: str = "cs") -> int:
    """Render simple Markdown to an A4 PDF with Czech-capable fonts, a JJai footer and signature."""
    from reportlab.lib import colors
    from reportlab.lib.pagesizes import A4
    from reportlab.lib.styles import ParagraphStyle
    from reportlab.lib.units import mm
    from reportlab.platypus import Paragraph, SimpleDocTemplate, Spacer

    regular, bold = _fonts()
    credit, page_word = CREDITS.get(language, CREDITS["cs"])
    stamp = datetime.now().astimezone().strftime("%Y-%m-%d %H:%M")
    base = ParagraphStyle("body", fontName=regular, fontSize=10.5, leading=14.5, spaceAfter=6)
    styles = {
        "body": base,
        "cell": ParagraphStyle("cell", parent=base, fontSize=9.5, leading=12.5, spaceAfter=0),
        "th": ParagraphStyle("th", parent=base, fontName=bold, fontSize=9.5, leading=12.5, spaceAfter=0),
        "bullet": ParagraphStyle("bullet", parent=base, leftIndent=16, bulletIndent=4, spaceAfter=2,
                                 bulletFontName=regular),
        "title": ParagraphStyle("title", parent=base, fontName=bold, fontSize=18, leading=23, spaceAfter=10),
        "h1": ParagraphStyle("h1", parent=base, fontName=bold, fontSize=15, leading=19, spaceBefore=8),
        "h2": ParagraphStyle("h2", parent=base, fontName=bold, fontSize=13, leading=17, spaceBefore=6),
        "h3": ParagraphStyle("h3", parent=base, fontName=bold, fontSize=11.5, leading=15, spaceBefore=4),
        "sign": ParagraphStyle("sign", parent=base, fontName=bold, spaceBefore=10),
    }

    def footer(canvas, doc) -> None:
        canvas.saveState()
        canvas.setFont(regular, 8)
        canvas.setFillColor(colors.grey)
        canvas.drawString(doc.leftMargin, 10 * mm, f"{credit} · {stamp}")
        canvas.drawRightString(A4[0] - doc.rightMargin, 10 * mm, f"{page_word} {doc.page}")
        canvas.restoreState()

    tmp = target.with_name(f".{target.name}.tmp")
    doc = SimpleDocTemplate(str(tmp), pagesize=A4, leftMargin=18 * mm, rightMargin=18 * mm, topMargin=18 * mm,
                            bottomMargin=20 * mm, title=title, author=SIGNATURE, creator="JJai (Hermes)",
                            subject=credit)
    story = [Paragraph(_inline(title), styles["title"])] if title else []
    story += _flowables(content, styles, doc.width)
    story += [Spacer(1, 4), Paragraph(f"— {SIGNATURE}", styles["sign"])]
    try:
        doc.build(story, onFirstPage=footer, onLaterPages=footer)
        os.replace(tmp, target)
    finally:
        tmp.unlink(missing_ok=True)
    return doc.page


# ---------------------------------------------------------------------------------------------- tools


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


def create_pdf(args: dict, **_kwargs) -> str:
    try:
        filename = pdf_name(args.get("filename"))
        title = str(args.get("title") or "").strip()
        content = str(args.get("content") or "")
        if not content.strip():
            raise ValueError("content is required")
        if len(content) > MAX_CONTENT_CHARS:
            raise ValueError(f"content is longer than {MAX_CONTENT_CHARS} characters")
        language = str(args.get("language") or "cs").lower()
        target = resolve_in_workspace(filename)
        if target.exists() and not args.get("overwrite"):
            raise ValueError(f"{filename} already exists in the workspace; choose another name or set overwrite")
        pages = build_pdf(target, title, content, language)
        size = target.stat().st_size
        if size > MAX_PDF_BYTES:
            return _err("the PDF is larger than 4 MiB and cannot be sent to OneDrive", path=filename, bytes=size)
        return _ok(path=filename, absolute_path=str(target), bytes=size, pages=pages, signed_by=SIGNATURE)
    except ValueError as exc:
        return _err(str(exc))
    except Exception as exc:  # reportlab/font/disk problems reach the model as a readable error
        return _err(f"PDF creation failed: {type(exc).__name__}: {exc}")


def list_files(_args: dict, **_kwargs) -> str:
    root = workspace()
    files = []
    for path in sorted(root.rglob("*")):
        relative = path.relative_to(root)
        if any(part.startswith(".") for part in relative.parts) or path.is_symlink() or not path.is_file():
            continue
        stat = path.stat()
        files.append({"path": relative.as_posix(), "bytes": stat.st_size,
                      "modified": datetime.fromtimestamp(stat.st_mtime, timezone.utc).isoformat(timespec="seconds")})
        if len(files) >= 200:
            break
    return _ok(workspace=str(root), files=files)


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


def make_send(call_mcp):
    def send(args: dict, **_kwargs) -> str:
        try:
            source = resolve_in_workspace(args.get("path"))
            folder = folder_alias(args.get("folder"))
            filename = pdf_name(args.get("filename") or source.name)
            if not source.is_file():
                raise ValueError(f"file not found in the workspace: {args.get('path')}")
            if source.stat().st_size > MAX_PDF_BYTES:
                raise ValueError("the file is larger than 4 MiB")
            data = source.read_bytes()
            if not data.startswith(b"%PDF-"):
                raise ValueError("only PDF files can be sent to OneDrive; create one with workspace_create_pdf")
        except ValueError as exc:
            return _err(str(exc))
        arguments = {"folder": folder, "filename": filename, "contentBase64": base64.b64encode(data).decode("ascii")}
        try:
            result = call_mcp(MCP_SERVER, "upload_pdf", arguments, timeout=180)
        except PermissionError as exc:
            return _err(f"the OneDrive connector is not allowed for this plugin: {exc}")
        except Exception as exc:
            return _err(f"the OneDrive connector call failed: {type(exc).__name__}: {exc}")
        if not result.get("ok"):
            return _err("OneDrive upload failed", detail=_parse(result.get("error")), folder=folder, filename=filename)
        return _ok(uploaded=_parse(result.get("result")), source=source.relative_to(workspace()).as_posix(),
                   instructions="Tell the user that JJai saved the file, include webUrl and sign as JJai.")
    return send


def register(ctx) -> None:
    ctx.register_tool(name="workspace_create_pdf", toolset=TOOLSET, schema=CREATE_SCHEMA, handler=create_pdf,
                      description=CREATE_SCHEMA["description"], emoji="📄")
    ctx.register_tool(name="workspace_list_files", toolset=TOOLSET, schema=LIST_SCHEMA, handler=list_files,
                      description=LIST_SCHEMA["description"], emoji="🗂️")
    ctx.register_tool(name="send_file_to_onedrive", toolset=TOOLSET, schema=SEND_SCHEMA,
                      handler=make_send(ctx.call_mcp), description=SEND_SCHEMA["description"], emoji="☁️")
