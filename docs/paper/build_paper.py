#!/usr/bin/env python3
"""Build the paper and restore links from its preserved PDF body."""

from pathlib import Path
import re
import subprocess

import fitz


def main():
    paper = Path(__file__).resolve().parent
    build = paper / ".build"
    build.mkdir(exist_ok=True)
    stem = "root_unity_wheel_paper"
    command = [
        "pdflatex", "-interaction=nonstopmode", "-halt-on-error",
        f"-output-directory={build}", f"{stem}.tex",
    ]
    for _ in range(2):
        result = subprocess.run(command, cwd=paper, capture_output=True, text=True)
        if result.returncode:
            raise RuntimeError(result.stdout + result.stderr)
    log = (build / f"{stem}.log").read_text(errors="replace")
    failures = re.findall(
        r"^.*(?:Overfull \\[hv]box|undefined references|Citation .* undefined|"
        r"Reference .* undefined|multiply defined).*$", log, re.MULTILINE,
    )
    if failures:
        raise RuntimeError("Unresolved layout or reference warnings:\n" + "\n".join(failures))

    original = fitz.open(paper / f"{stem}.original.pdf")
    document = fitz.open(build / f"{stem}.pdf")
    if len(original) != 10 or len(document) <= 10:
        raise RuntimeError("Unexpected original or revised page count")
    for i in range(9):
        normalize = lambda text: " ".join(text.split())
        if normalize(original[i].get_text()) != normalize(document[i].get_text()):
            raise RuntimeError(f"Original body text changed on page {i + 1}")

    # pdfpages preserves page artwork and text, but omits PDF annotations.
    # Recreate the original citations against the rebuilt bibliography.
    destinations = document.resolve_names()
    restored = 0
    expected_citations = []
    for i in range(9):
        for link in original[i].get_links():
            name = link.get("nameddest")
            if name:
                target = destinations.get(name)
                if not target or target.get("page", -1) < 0:
                    raise RuntimeError(f"Missing original citation destination: {name}")
                # resolve_names returns bottom-left PDF coordinates, while
                # insert_link expects top-left PyMuPDF page coordinates.
                point = fitz.Point(target["to"]) * document[target["page"]].transformation_matrix
                document[i].insert_link({
                    "kind": fitz.LINK_GOTO, "from": link["from"],
                    "page": target["page"], "to": point,
                })
                expected_citations.append((i, link["from"], target["page"], point))
            elif link["kind"] == fitz.LINK_URI:
                document[i].insert_link({
                    "kind": fitz.LINK_URI, "from": link["from"], "uri": link["uri"],
                })
            elif link["kind"] == fitz.LINK_GOTO and link.get("page", -1) < 9:
                document[i].insert_link({
                    "kind": fitz.LINK_GOTO, "from": link["from"],
                    "page": link["page"], "to": link["to"],
                })
            else:
                raise RuntimeError(f"Unhandled original link: {link}")
            restored += 1
    old_outline = [entry for entry in original.get_toc() if entry[2] <= 9]
    document.set_toc(old_outline + document.get_toc())
    output = paper / f"{stem}.albert_meyburgh.pdf"
    document.save(output, garbage=4, deflate=True)
    pages = len(document)
    document.close()
    original.close()
    with fitz.open(output) as checked:
        if checked.page_count != pages:
            raise RuntimeError("Saved PDF failed page-count verification")
        if sum(len(checked[i].get_links()) for i in range(9)) != restored:
            raise RuntimeError("Saved PDF failed original-link verification")
        for page, rectangle, target_page, point in expected_citations:
            matches = [link for link in checked[page].get_links()
                       if (link["from"] - rectangle).norm() < 0.01]
            if len(matches) != 1 or matches[0].get("page") != target_page:
                raise RuntimeError("Saved PDF failed citation-target verification")
            if abs(matches[0]["to"] - point) > 0.01:
                raise RuntimeError("Saved PDF failed citation-position verification")
    print(f"Built {output.name}: {pages} pages; original body and {restored} links preserved.")


if __name__ == "__main__":
    main()
