"""Build WOFF2 unicode-range subsets of the vendored TTF fonts.

Usage (from shared/frontend-foundation):
    python scripts/subset-fonts.py

Reads src/styles/fonts/<name>.ttf and writes
src/styles/fonts/<name>-<subset>.woff2 for the latin, latin-ext, vietnamese
and symbols subsets (a subset is skipped when the font has no glyphs in it).
Prints the @font-face unicode-range values used in src/styles/_fonts.scss.

Requires fontTools. WOFF2 needs Brotli: the Python `brotli` module is used
when installed; otherwise compression is delegated to Node's built-in
zlib.brotliCompressSync (same Google Brotli library), so no extra download
is needed on machines that have Node.
"""
from __future__ import annotations

import subprocess
import sys
import types
from pathlib import Path

from fontTools import subset
from fontTools.ttLib import TTFont

ROOT = Path(__file__).resolve().parent.parent
FONTS = ROOT / "src" / "styles" / "fonts"

SOURCES = [
    "inter-400", "inter-500", "inter-600", "inter-700",
    "ibm-plex-sans-400", "ibm-plex-sans-500", "ibm-plex-sans-600", "ibm-plex-sans-700",
    "ibm-plex-mono-400", "ibm-plex-mono-500",
    "source-serif-400", "source-serif-500", "source-serif-600",
]

# Google Fonts subset ranges, plus a symbols subset for arrows/math/shapes
# that the original full TTFs covered.
SUBSETS: dict[str, str] = {
    "vietnamese": "U+0102-0103, U+0110-0111, U+0128-0129, U+0168-0169, U+01A0-01A1, "
    "U+01AF-01B0, U+0300-0301, U+0303-0304, U+0308-0309, U+0323, U+0329, U+1EA0-1EF9, U+20AB",
    "latin-ext": "U+0100-02BA, U+02BD-02C5, U+02C7-02CC, U+02CE-02D7, U+02DD-02FF, U+0304, "
    "U+0308, U+0329, U+1D00-1DBF, U+1E00-1E9F, U+1EF2-1EFF, U+2020, U+20A0-20AB, U+20AD-20C0, "
    "U+2113, U+2C60-2C7F, U+A720-A7FF",
    "latin": "U+0000-00FF, U+0131, U+0152-0153, U+02BB-02BC, U+02C6, U+02DA, U+02DC, U+0304, "
    "U+0308, U+0329, U+2000-206F, U+20AC, U+2122, U+2191, U+2193, U+2212, U+2215, U+FEFF, U+FFFD",
    "symbols": "U+2100-2112, U+2114-2121, U+2123-214F, U+2190, U+2192, U+2194-2211, "
    "U+2213-2214, U+2216-23FF, U+2460-24FF, U+25A0-27BF",
}


def parse_ranges(spec: str) -> set[int]:
    codepoints: set[int] = set()
    for part in spec.split(","):
        part = part.strip().removeprefix("U+")
        if "-" in part:
            start, end = part.split("-")
            codepoints.update(range(int(start, 16), int(end, 16) + 1))
        else:
            codepoints.add(int(part, 16))
    return codepoints


def install_brotli_shim() -> None:
    try:
        import brotli  # noqa: F401
        return
    except ImportError:
        pass
    script = (
        "const z=require('zlib');const c=[];process.stdin.on('data',d=>c.push(d));"
        "process.stdin.on('end',()=>{const q=+process.argv[1];const m=+process.argv[2];"
        "process.stdout.write(z.brotliCompressSync(Buffer.concat(c),{params:{"
        "[z.constants.BROTLI_PARAM_QUALITY]:q,[z.constants.BROTLI_PARAM_MODE]:m}}));});"
    )

    def compress(data: bytes, mode: int = 0, quality: int = 11, lgwin: int = 22, lgblock: int = 0) -> bytes:
        result = subprocess.run(["node", "-e", script, str(quality), str(mode)], input=data,
                                capture_output=True, check=True)
        return result.stdout

    def decompress(data: bytes) -> bytes:
        result = subprocess.run(["node", "-e", "const z=require('zlib');const c=[];process.stdin.on('data',d=>c.push(d));"
                                 "process.stdin.on('end',()=>process.stdout.write(z.brotliDecompressSync(Buffer.concat(c))));"],
                                input=data, capture_output=True, check=True)
        return result.stdout

    shim = types.ModuleType("brotli")
    shim.MODE_GENERIC, shim.MODE_TEXT, shim.MODE_FONT = 0, 1, 2
    shim.compress, shim.decompress = compress, decompress
    sys.modules["brotli"] = shim
    import fontTools.ttLib.woff2 as woff2
    woff2.brotli = shim


def main() -> None:
    install_brotli_shim()
    for name in SOURCES:
        source = FONTS / f"{name}.ttf"
        cmap = set(TTFont(source)["cmap"].getBestCmap())
        for subset_name, spec in SUBSETS.items():
            unicodes = sorted(parse_ranges(spec) & cmap)
            target = FONTS / f"{name}-{subset_name}.woff2"
            if not unicodes:
                target.unlink(missing_ok=True)
                print(f"skip {target.name}: no glyphs")
                continue
            options = subset.Options()
            options.flavor = "woff2"
            options.layout_features = ["*"]
            options.name_IDs = ["*"]
            options.notdef_outline = True
            options.hinting = False
            options.desubroutinize = True
            font = TTFont(source)
            subsetter = subset.Subsetter(options)
            subsetter.populate(unicodes=unicodes)
            subsetter.subset(font)
            font.flavor = "woff2"
            font.save(target)
            print(f"{target.name}: {len(unicodes)} codepoints, {target.stat().st_size} bytes")


if __name__ == "__main__":
    main()
