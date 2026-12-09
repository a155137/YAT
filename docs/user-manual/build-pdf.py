"""Reproducible Markdown-to-PDF generator for YAT User Manual (v0.9.x).

Requirements:
  - Python 3.10+ (standard library only; no third-party pip packages required)
  - Microsoft Edge or Google Chrome installed on Windows/macOS/Linux

Usage:
  py build-pdf.py
  py build-pdf.py --input YAT-User-Manual-v0.9.x-zh-TW.md --output YAT-User-Manual-v0.9.x-zh-TW.pdf
"""

import argparse
import html
import os
import re
import shutil
import subprocess
import zlib

SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
DEFAULT_MD = os.path.join(SCRIPT_DIR, "YAT-User-Manual-v0.9.x-zh-TW.md")
DEFAULT_PDF = os.path.join(SCRIPT_DIR, "YAT-User-Manual-v0.9.x-zh-TW.pdf")


def find_browser(explicit: str | None = None) -> str:
    if explicit and os.path.exists(explicit):
        return explicit
    candidates = [
        shutil.which("msedge"),
        shutil.which("chrome"),
        r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        r"C:\Program Files\Google\Chrome\Application\chrome.exe",
    ]
    for c in candidates:
        if c and os.path.exists(c):
            return c
    raise FileNotFoundError("Microsoft Edge or Google Chrome is required to generate the PDF.")


def inline_fmt(s: str) -> str:
    s = re.sub(
        r"\[([^\]]+)\]\((https?://[^)]+)\)",
        lambda m: f'<a href="{html.escape(m.group(2))}">{html.escape(m.group(1))}</a>',
        s,
    )
    s = re.sub(r"`([^`]+)`", lambda m: f"<code>{html.escape(m.group(1))}</code>", s)
    s = re.sub(r"\*\*([^*]+)\*\*", r"<strong>\1</strong>", s)
    s = re.sub(r"\*([^*]+)\*", r"<em>\1</em>", s)
    return s


def parse_markdown(lines: list[str]):
    out: list[str] = []
    chapters: list[tuple[str, str]] = []
    i = 0
    in_ul = False
    in_ol = False
    in_nested_ul = False
    in_html_block = False
    in_code_block = False
    code_fence = "```"
    code_lines: list[str] = []
    cover_closed = False

    def close_lists():
        nonlocal in_ul, in_ol, in_nested_ul
        if in_nested_ul:
            out.append("</ul></li></ol>")
            in_nested_ul = False
            in_ol = False
        elif in_ol:
            out.append("</li></ol>")
            in_ol = False
        if in_ul:
            out.append("</ul>")
            in_ul = False

    has_toc = any(l.strip() == "<!-- TOC -->" for l in lines)
    while i < len(lines):
        line = lines[i]
        stripped = line.strip()

        if in_code_block:
            if stripped == code_fence:
                out.append("<pre><code>" + html.escape("\n".join(code_lines)) + "</code></pre>")
                code_lines = []
                in_code_block = False
            else:
                code_lines.append(line.rstrip("\r\n"))
            i += 1
            continue

        m_fence = re.match(r"^(`{3,})(.*)$", stripped)
        if m_fence:
            close_lists()
            in_code_block = True
            code_fence = m_fence.group(1)
            code_lines = []
            i += 1
            continue

        if in_html_block:
            out.append(line)
            if stripped in ("</div>", "</figure>"):
                in_html_block = False
            i += 1
            continue

        if not stripped:
            close_lists()
            i += 1
            continue

        if stripped == "<!-- TOC -->":
            close_lists()
            if not cover_closed:
                out.append("</div>")
                cover_closed = True
            out.append("<!-- TOC_PLACEHOLDER -->")
            i += 1
            continue

        if stripped.startswith("<div") or stripped.startswith("<figure"):
            close_lists()
            if i == 0:
                out.append('<div class="cover-page">')
            out.append(line)
            if not (stripped.endswith("</div>") or stripped.endswith("</figure>")):
                in_html_block = True
            i += 1
            continue

        if stripped == "---":
            close_lists()
            if not cover_closed and not has_toc:
                out.append("</div>")
                cover_closed = True
            elif cover_closed:
                out.append("<hr />")
            i += 1
            continue

        m_h = re.match(r"^(#{1,4})\s+(.*)$", stripped)
        if m_h:
            close_lists()
            lvl = len(m_h.group(1))
            title_raw = m_h.group(2)
            if lvl == 2:
                anchor = f"ch{len(chapters) + 1:02d}"
                chapters.append((anchor, title_raw))
                out.append(
                    f'<h2 id="{anchor}" class="section-title">{inline_fmt(title_raw)}</h2>'
                )
            else:
                out.append(f"<h{lvl}>{inline_fmt(title_raw)}</h{lvl}>")
            i += 1
            continue

        m_img = re.match(r"^!\[([^\]]*)\]\(([^)]+)\)$", stripped)
        if m_img:
            close_lists()
            alt = html.escape(m_img.group(1))
            src = html.escape(m_img.group(2))
            if any(k in src for k in ("05-", "05b-", "24-")):
                cls = "shot shot-compact"
            elif any(k in src for k in ("06-", "19-", "20-", "21-", "22-", "23-")):
                cls = "shot shot-tall"
            else:
                cls = "shot"
            out.append(
                f'<figure class="{cls}"><img src="{src}" alt="{alt}" /><figcaption>{alt}</figcaption></figure>'
            )
            i += 1
            continue

        if (
            stripped.startswith("|")
            and i + 1 < len(lines)
            and re.match(r"^\|[\s:\-\|]+\|$", lines[i + 1].strip())
        ):
            close_lists()
            headers = [c.strip() for c in stripped.strip("|").split("|")]
            i += 2
            rows = []
            while i < len(lines) and lines[i].strip().startswith("|"):
                rows.append([c.strip() for c in lines[i].strip().strip("|").split("|")])
                i += 1
            out.append(
                "<table><thead><tr>"
                + "".join(f"<th>{inline_fmt(h)}</th>" for h in headers)
                + "</tr></thead><tbody>"
            )
            for r in rows:
                out.append(
                    "<tr>" + "".join(f"<td>{inline_fmt(c)}</td>" for c in r) + "</tr>"
                )
            out.append("</tbody></table>")
            continue

        if stripped.startswith("> "):
            close_lists()
            bq_lines = [inline_fmt(stripped[2:])]
            while i + 1 < len(lines) and lines[i + 1].strip().startswith("> "):
                i += 1
                bq_lines.append(inline_fmt(lines[i].strip()[2:]))
            out.append(f"<blockquote>{'<br />'.join(bq_lines)}</blockquote>")
            i += 1
            continue

        m_ol = re.match(r"^(\s*)\d+\.\s+(.*)$", line)
        if m_ol:
            if in_nested_ul:
                out.append("</ul></li>")
                in_nested_ul = False
            elif in_ol:
                out.append("</li>")
            if in_ul:
                out.append("</ul>")
                in_ul = False
            if not in_ol:
                out.append("<ol>")
                in_ol = True
            out.append(f"<li>{inline_fmt(m_ol.group(2))}")
            i += 1
            continue

        m_ul = re.match(r"^(\s*)[-\*]\s+(.*)$", line)
        if m_ul:
            indent = len(m_ul.group(1))
            if in_ol and indent >= 2:
                if not in_nested_ul:
                    out.append("<ul>")
                    in_nested_ul = True
                out.append(f"<li>{inline_fmt(m_ul.group(2))}</li>")
            else:
                if in_nested_ul:
                    out.append("</ul></li></ol>")
                    in_nested_ul = False
                    in_ol = False
                elif in_ol:
                    out.append("</li></ol>")
                    in_ol = False
                if not in_ul:
                    out.append("<ul>")
                    in_ul = True
                out.append(f"<li>{inline_fmt(m_ul.group(2))}</li>")
            i += 1
            continue

        close_lists()
        out.append(f"<p>{inline_fmt(stripped)}</p>")
        i += 1

    close_lists()
    return "\n".join(out), chapters


def build_toc_html(chapters: list[tuple[str, str]], page_map: dict[str, int]) -> str:
    rows = []
    for anchor, title in chapters:
        pg = page_map.get(anchor, "—")
        rows.append(
            f'<div class="toc-row">'
            f'<a href="#{anchor}">{html.escape(title)}</a>'
            f'<span class="toc-dots"></span>'
            f'<a class="toc-page" href="#{anchor}">{pg}</a>'
            f"</div>"
        )
    return (
        '<div class="toc-page-block">'
        '<h2 class="toc-heading">目錄（Table of Contents）</h2>'
        + "\n".join(rows)
        + "</div>"
    )


def render_pdf(html_content: str, html_path: str, out_pdf: str, browser_path: str):
    with open(html_path, "w", encoding="utf-8") as f:
        f.write(html_content)
    subprocess.run(
        [
            browser_path,
            "--headless=new",
            "--disable-gpu",
            "--no-pdf-header-footer",
            f"--print-to-pdf={out_pdf}",
            html_path,
        ],
        check=True,
    )


def extract_page_map(pdf_path: str) -> tuple[int, dict[str, int], int, bool]:
    with open(pdf_path, "rb") as f:
        raw = f.read()

    objs: dict[int, bytes] = {}
    for m in re.finditer(rb"(\d+)\s+0\s+obj\b(.*?)endobj", raw, re.S):
        objs[int(m.group(1))] = m.group(2)

    page_order: list[int] = []

    def walk_pages(node_id: int):
        body = objs.get(node_id, b"")
        if re.search(rb"/Type\s*/Pages\b", body):
            km = re.search(rb"/Kids\s*\[([^\]]+)\]", body, re.S)
            if km:
                for ref in re.findall(rb"(\d+)\s+0\s+R", km.group(1)):
                    walk_pages(int(ref))
        elif re.search(rb"/Type\s*/Page\b", body):
            page_order.append(node_id)

    root_pages = None
    for oid, body in objs.items():
        if re.search(rb"/Type\s*/Pages\b", body) and b"/Parent" not in body:
            root_pages = oid
            break
    if root_pages is not None:
        walk_pages(root_pages)
    if not page_order:
        page_order = [
            oid for oid, body in objs.items() if re.search(rb"/Type\s*/Page\b(?!s)", body)
        ]

    page_index = {oid: idx + 1 for idx, oid in enumerate(page_order)}

    decompressed_parts = [raw]
    for sm in re.finditer(rb"stream\r?\n(.*?)\r?\nendstream", raw, re.S):
        try:
            decompressed_parts.append(zlib.decompress(sm.group(1)))
        except Exception:
            pass
    blob = b"\n".join(decompressed_parts)

    dest_map: dict[str, int] = {}
    for m in re.finditer(rb"/(ch\d{2})\s*\[(\d+)\s+0\s+R\b", blob):
        name = m.group(1).decode("ascii")
        target_page_oid = int(m.group(2))
        if target_page_oid in page_index:
            dest_map[name] = page_index[target_page_oid]

    if not dest_map:
        for m in re.finditer(rb"/(ch\d{2})\s*(\d+)\s+0\s+R", blob):
            name = m.group(1).decode("ascii")
            dest_oid = int(m.group(2))
            dest_body = objs.get(dest_oid, b"")
            pm = re.search(rb"\[(\d+)\s+0\s+R\b", dest_body)
            if pm and int(pm.group(1)) in page_index:
                dest_map[name] = page_index[int(pm.group(1))]

    font_count = len(re.findall(rb"/FontDescriptor", raw))
    has_link = b"https://github.com/a155137/YAT/releases" in raw
    return len(page_order), dest_map, font_count, has_link


def wrap_html(body_html: str, is_quick_start: bool = False) -> str:
    doc_title = (
        "YAT v0.9.x 快速入門指南（Quick Start Guide）"
        if is_quick_start
        else "YAT v0.9.x 使用者操作手冊（User Manual）"
    )
    footer_left = (
        "YAT v0.9.x — Quick Start (zh-TW)"
        if is_quick_start
        else "YAT v0.9.x — User Manual (zh-TW)"
    )
    body_class = ' class="quick-start"' if is_quick_start else ""
    return f"""<!DOCTYPE html>
<html lang="zh-Hant">
<head>
<meta charset="utf-8" />
<title>{doc_title}</title>
<style>
  @page {{
    size: A4;
    margin: 12mm 14mm 14mm 14mm;
    @bottom-left {{
      content: "{footer_left}";
      font-family: "Microsoft JhengHei", "Noto Sans TC", sans-serif;
      font-size: 8.5pt;
      color: #64748b;
    }}
    @bottom-right {{
      content: "第 " counter(page) " 頁 / 共 " counter(pages) " 頁";
      font-family: "Microsoft JhengHei", "Noto Sans TC", sans-serif;
      font-size: 8.5pt;
      color: #64748b;
    }}
  }}
  @page :first {{
    @bottom-left {{ content: none; }}
    @bottom-right {{ content: none; }}
  }}
  * {{ box-sizing: border-box; }}
  body {{
    font-family: "Microsoft JhengHei", "Noto Sans TC", "Segoe UI", sans-serif;
    font-size: 9.6pt;
    line-height: 1.46;
    color: #1e293b;
    margin: 0;
  }}
  a {{ color: #0284c7; text-decoration: underline; }}
  .cover-page {{
    padding-top: 38mm;
    text-align: center;
    page-break-after: always;
    break-after: page;
  }}
  body.quick-start .cover-page {{
    padding-top: 4mm;
    padding-bottom: 6px;
    border-bottom: 1px solid #cbd5e1;
    margin-bottom: 10px;
    page-break-after: auto;
    break-after: auto;
  }}
  body.quick-start h2.section-title {{
    page-break-before: auto;
    break-before: auto;
    margin-top: 12px;
  }}
  .cover-page img {{
    border: none;
    margin-bottom: 10px;
  }}
  .cover-page h1 {{
    font-size: 23pt;
    color: #0f172a;
    margin: 8px 0 6px 0;
  }}
  .cover-page blockquote {{
    text-align: left;
    max-width: 86%;
    margin: 24px auto 0 auto;
  }}
  .toc-page-block {{
    page-break-after: always;
    break-after: page;
  }}
  .toc-heading {{
    font-size: 15pt;
    color: #0369a1;
    border-bottom: 2px solid #0284c7;
    padding-bottom: 4px;
    margin: 0 0 12px 0;
  }}
  .toc-row {{
    display: flex;
    align-items: baseline;
    margin: 6px 0;
    font-size: 10pt;
  }}
  .toc-row a {{
    color: #0f172a;
    text-decoration: none;
    font-weight: 600;
  }}
  .toc-row a:hover {{ color: #0284c7; }}
  .toc-dots {{
    flex: 1;
    border-bottom: 1px dotted #94a3b8;
    margin: 0 8px;
  }}
  .toc-row a.toc-page {{
    color: #0369a1;
    min-width: 24px;
    text-align: right;
  }}
  h2.section-title {{
    page-break-before: always;
    break-before: page;
    font-size: 13.5pt;
    color: #0369a1;
    border-bottom: 1.8px solid #bae6fd;
    padding-bottom: 3px;
    margin: 10px 0 6px 0;
    break-after: avoid;
    page-break-after: avoid;
  }}
  #ch01 {{ page-break-before: auto; break-before: auto; }}
  h3 {{
    font-size: 10.5pt;
    color: #0f172a;
    margin: 8px 0 3.5px 0;
    break-after: avoid;
    page-break-after: avoid;
  }}
  h4 {{
    font-size: 9.7pt;
    color: #334155;
    margin: 7px 0 3.5px 0;
    break-after: avoid;
    page-break-after: avoid;
  }}
  p {{ margin: 3px 0 5px 0; }}
  ul, ol {{ margin: 3px 0 5.5px 0; padding-left: 19px; }}
  li {{ margin: 1.5px 0; }}
  li > ul {{ margin: 2px 0 3px 0; }}
  code {{
    font-family: Consolas, "Cascadia Mono", monospace;
    font-size: 8.5pt;
    background: #f1f5f9;
    border: 1px solid #e2e8f0;
    border-radius: 3px;
    padding: 0.5px 4px;
    color: #0f172a;
  }}
  pre {{
    background: #f8fafc;
    border: 1px solid #cbd5e1;
    border-radius: 5px;
    padding: 8px 10px;
    margin: 5px 0 8px 0;
    white-space: pre-wrap;
    word-break: break-word;
    font-size: 7.8pt;
    line-height: 1.38;
  }}
  pre code {{
    background: transparent;
    border: none;
    padding: 0;
    font-size: 7.8pt;
  }}
  hr {{
    border: none;
    border-top: 1px solid #cbd5e1;
    margin: 8px 0 10px 0;
  }}
  table {{
    width: 100%;
    border-collapse: collapse;
    margin: 5px 0 7px 0;
    font-size: 8.5pt;
    break-inside: avoid;
    page-break-inside: avoid;
  }}
  th, td {{
    border: 1px solid #cbd5e1;
    padding: 3.5px 6px;
    text-align: left;
    vertical-align: top;
  }}
  th {{
    background: #f1f5f9;
    color: #0f172a;
    font-weight: 700;
  }}
  blockquote {{
    margin: 5px 0 7px 0;
    padding: 5.5px 10px;
    background: #f0f9ff;
    border-left: 3px solid #0284c7;
    font-size: 8.7pt;
    color: #0c4a6e;
    break-inside: avoid;
  }}
  .fig-row {{
    display: flex;
    justify-content: space-between;
    align-items: flex-start;
    gap: 8px;
    margin: 5px 0 7px 0;
    break-inside: avoid;
    page-break-inside: avoid;
  }}
  .fig-row figure.shot {{
    margin: 0;
  }}
  .fig-row figure.shot img {{
    max-width: 100%;
    max-height: 68mm;
  }}
  body.quick-start figure.shot img,
  body.quick-start .fig-row figure.shot img {{
    max-height: 66mm;
  }}
  figure.shot {{
    margin: 5px auto 7px auto;
    text-align: center;
    break-inside: avoid;
    page-break-inside: avoid;
  }}
  figure.shot img {{
    max-width: 92%;
    max-height: 74mm;
    border: 1px solid #cbd5e1;
    border-radius: 4px;
    box-shadow: 0 1px 4px rgba(15, 23, 42, 0.08);
  }}
  figure.shot-tall img {{
    max-width: 96%;
    max-height: 86mm;
  }}
  figure.shot-compact img {{
    max-width: 88%;
    max-height: 62mm;
  }}
  figure.shot figcaption {{
    font-size: 8.1pt;
    color: #475569;
    margin-top: 2.5px;
  }}
</style>
</head>
<body{body_class}>
{body_html}
</body>
</html>
"""


def main():
    parser = argparse.ArgumentParser(description="Build YAT User Manual PDF from Markdown.")
    parser.add_argument("--input", default=DEFAULT_MD, help="Input Markdown file path")
    parser.add_argument("--output", default=DEFAULT_PDF, help="Output PDF file path")
    parser.add_argument("--browser", default=None, help="Path to msedge.exe or chrome.exe")
    args = parser.parse_args()

    md_path = os.path.abspath(args.input)
    pdf_path = os.path.abspath(args.output)
    html_path = os.path.join(os.path.dirname(pdf_path), "_manual_build.html")
    browser_path = find_browser(args.browser)

    with open(md_path, "r", encoding="utf-8") as f:
        lines = f.read().splitlines()

    is_quick_start = "quick-start" in md_path.lower() or not any(l.strip() == "<!-- TOC -->" for l in lines)
    raw_body, chapters = parse_markdown(lines)

    toc_pass1 = build_toc_html(chapters, {})
    render_pdf(wrap_html(raw_body.replace("<!-- TOC_PLACEHOLDER -->", toc_pass1), is_quick_start), html_path, pdf_path, browser_path)
    _, page_map, _, _ = extract_page_map(pdf_path)

    toc_pass2 = build_toc_html(chapters, page_map)
    render_pdf(wrap_html(raw_body.replace("<!-- TOC_PLACEHOLDER -->", toc_pass2), is_quick_start), html_path, pdf_path, browser_path)
    pages2, page_map2, fonts, has_link = extract_page_map(pdf_path)

    if os.path.exists(html_path):
        os.remove(html_path)

    print(
        f"PDF_GENERATED={pdf_path} | Pages={pages2} | TOCEntries={len(page_map2)}/{len(chapters)} | FontDescriptors={fonts} | HasReleaseLink={has_link}"
    )
    for anchor, title in chapters:
        print(f"  TOC {anchor}: p.{page_map2.get(anchor, '?')} — {title}")


if __name__ == "__main__":
    main()
