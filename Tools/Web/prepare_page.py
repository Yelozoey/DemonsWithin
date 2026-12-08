"""Prepare Unity's generated HTML for browser canvas input and round recording."""

from pathlib import Path
import shutil
import sys


ANCHOR = 'let canvas = document.querySelector("#unity-canvas");'
CANVAS_CONTEXT_MENU = 'canvas.addEventListener("contextmenu", event => event.preventDefault());'
CANVAS_INPUT = """
      // Demons Within canvas input
      canvas.addEventListener("pointerdown", () => canvas.focus());
      if (canvas.requestPointerLock) {
        const lockCanvas = canvas.requestPointerLock.bind(canvas);
        canvas.requestPointerLock = (...args) => {
          const request = lockCanvas(...args);
          return request?.catch?.(error => {
            if (!["WrongDocumentError", "NotAllowedError", "SecurityError"].includes(error.name)) throw error;
          });
        };
      }
"""


def prepare(index):
    source = index.read_text(encoding="utf-8")
    if "// Demons Within canvas input" not in source:
        if source.count(ANCHOR) != 1:
            raise ValueError("Unrecognized Unity Web HTML template")
        source = source.replace(ANCHOR, ANCHOR + CANVAS_INPUT)
    if CANVAS_CONTEXT_MENU not in source:
        source = source.replace(ANCHOR, ANCHOR + "\n      " + CANVAS_CONTEXT_MENU, 1)
    script = "demons-web-telemetry.js"
    shutil.copyfile(Path(__file__).with_name(script), index.with_name(script))
    if script not in source:
        source = source.replace("</head>", f'<script src="/{script}"></script>\n</head>', 1)
    staged = index.with_suffix(".html.tmp")
    staged.write_text(source, encoding="utf-8")
    staged.replace(index)


if __name__ == "__main__":
    prepare(Path(sys.argv[1]) / "index.html")
