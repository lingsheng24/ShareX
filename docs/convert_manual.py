# -*- coding: utf-8 -*-
"""将 使用手册.md 转换为单文件 HTML（内联样式），随安装包分发。"""
import html
import re
from pathlib import Path

BASE = Path(__file__).parent
MD = BASE / "使用手册.md"
OUT = BASE / "使用手册.html"


def inline(text: str) -> str:
    """处理行内标记：代码、加粗、链接。"""
    text = html.escape(text, quote=False)
    text = re.sub(r"`([^`]+)`", r"<code>\1</code>", text)
    text = re.sub(r"\*\*([^*]+)\*\*", r"<strong>\1</strong>", text)
    return text


def render(md: str) -> str:
    lines = md.splitlines()
    out = []
    i = 0
    n = len(lines)

    while i < n:
        line = lines[i]

        # 空行
        if not line.strip():
            i += 1
            continue

        # 分隔线
        if re.match(r"^---+\s*$", line):
            out.append("<hr>")
            i += 1
            continue

        # 标题
        m = re.match(r"^(#{1,6})\s+(.*)$", line)
        if m:
            level = len(m.group(1))
            out.append(f"<h{level}>{inline(m.group(2))}</h{level}>")
            i += 1
            continue

        # 引用块（连续 > 行）
        if line.startswith(">"):
            quote = []
            while i < n and lines[i].startswith(">"):
                quote.append(inline(lines[i].lstrip("> ").rstrip()))
                i += 1
            out.append("<blockquote>" + "<br>".join(quote) + "</blockquote>")
            continue

        # 表格
        if line.strip().startswith("|") and i + 1 < n and re.match(r"^\s*\|[\s:|-]+\|\s*$", lines[i + 1]):
            header = [c.strip() for c in line.strip().strip("|").split("|")]
            i += 2
            rows = []
            while i < n and lines[i].strip().startswith("|"):
                rows.append([c.strip() for c in lines[i].strip().strip("|").split("|")])
                i += 1
            thead = "".join(f"<th>{inline(c)}</th>" for c in header)
            tbody = "".join(
                "<tr>" + "".join(f"<td>{inline(c)}</td>" for c in row) + "</tr>"
                for row in rows
            )
            out.append(f"<table><thead><tr>{thead}</tr></thead><tbody>{tbody}</tbody></table>")
            continue

        # 有序列表
        if re.match(r"^\d+\.\s+", line):
            items = []
            while i < n and re.match(r"^\d+\.\s+", lines[i]):
                items.append(re.sub(r"^\d+\.\s+", "", lines[i]))
                i += 1
            out.append("<ol>" + "".join(f"<li>{inline(x)}</li>" for x in items) + "</ol>")
            continue

        # 无序列表
        if re.match(r"^[-*]\s+", line):
            items = []
            while i < n and re.match(r"^[-*]\s+", lines[i]):
                items.append(re.sub(r"^[-*]\s+", "", lines[i]))
                i += 1
            out.append("<ul>" + "".join(f"<li>{inline(x)}</li>" for x in items) + "</ul>")
            continue

        # 普通段落（连续非特殊行合并）
        para = [line.strip()]
        i += 1
        while i < n:
            nxt = lines[i]
            if (not nxt.strip() or nxt.startswith(("#", ">", "|", "- ", "* "))
                    or re.match(r"^\d+\.\s+", nxt) or re.match(r"^---+\s*$", nxt)):
                break
            para.append(nxt.strip())
            i += 1
        out.append("<p>" + inline(" ".join(para)) + "</p>")

    return "\n".join(out)


CSS = """
:root { color-scheme: light; }
* { box-sizing: border-box; }
body {
  max-width: 900px; margin: 0 auto; padding: 40px 24px 80px;
  font-family: "Microsoft YaHei", "PingFang SC", "Segoe UI", sans-serif;
  font-size: 15px; line-height: 1.85; color: #24292f; background: #fff;
}
h1 { font-size: 30px; border-bottom: 2px solid #d0d7de; padding-bottom: 12px; }
h2 { font-size: 22px; margin-top: 40px; border-bottom: 1px solid #d8dee4; padding-bottom: 8px; }
h3 { font-size: 18px; margin-top: 28px; }
h1,h2,h3,h4 { color: #1f2328; }
hr { border: 0; border-top: 1px solid #d8dee4; margin: 32px 0; }
table { border-collapse: collapse; width: 100%; margin: 16px 0; font-size: 14px; }
th, td { border: 1px solid #d0d7de; padding: 9px 12px; text-align: left; vertical-align: top; }
th { background: #f6f8fa; font-weight: 600; }
tr:nth-child(even) td { background: #fafbfc; }
code { background: #f6f8fa; padding: 2px 6px; border-radius: 5px; font-family: Consolas, monospace; font-size: 13px; color: #cf222e; }
blockquote { margin: 16px 0; padding: 12px 18px; border-left: 4px solid #0969da; background: #f6f8fa; color: #57606a; }
ul, ol { padding-left: 26px; }
li { margin: 4px 0; }
strong { font-weight: 600; }
""".strip()


def main():
    md = MD.read_text(encoding="utf-8")
    body = render(md)
    doc = f"""<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="UTF-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>ShareX 增强版 使用手册</title>
<style>{CSS}</style>
</head>
<body>
{body}
</body>
</html>
"""
    OUT.write_text(doc, encoding="utf-8")
    print(f"已生成: {OUT} ({len(doc)} 字符)")


if __name__ == "__main__":
    main()
