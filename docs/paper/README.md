# Paper source and build

The published file is `root_unity_wheel_paper.albert_meyburgh.pdf`.

The repository originally contained only a compiled ten-page PDF. Its body
(pages 1-9) is preserved without rewriting or re-typesetting in
`root_unity_wheel_paper.original.pdf`. The new Appendix A, **Analog physical
implementations of the spectral wheel**, follows the conclusion. A rebuilt
bibliography retains references 1-15 in their original order and adds four
references for wave-optical sieving and TWINKLE.

- `root_unity_wheel_paper.tex`: document wrapper and original-body inclusion.
- `analog_spectral_sieve.tex`: editable appendix with derivations, implementation
  proposals, prior work, precision limits, and evaluation criteria.
- `references.tex`: complete bibliography.
- `build_paper.py`: compiles the document, verifies the original body text, and
  restores its clickable citations against the new bibliography.

From this directory, run:

```sh
python build_paper.py
```

Requirements: Python 3, PyMuPDF (`pip install pymupdf`), and a working pdfLaTeX
installation with `geometry`, `amsmath`, `amssymb`, `microtype`, `pdfpages`, and
`hyperref`, and `xurl`. Intermediate TeX files go into `.build/`. The original PDF is a build
input, not the current published manuscript; keep it unchanged unless the
original editable manuscript becomes available.

The appendix distinguishes ideal sampled identities from proposed physical
devices. It claims neither a new hardware demonstration nor a measured advantage
over digital wheel sieving. The original manuscript's advice against evaluating
complex roots applies to conventional digital implementations; the appendix
discusses a different physical implementation cost model.
