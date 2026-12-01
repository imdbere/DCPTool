"""Claude Code PostToolUse hook: format a C# file after Claude writes or edits it.

Runs `dotnet format whitespace` in folder mode on just that file (about 2 s, no project load),
using the rules in .editorconfig. Skips non-C# files and the v1 sources in DCP-Tool/.
Never blocks: problems are printed to stderr and the hook exits 0.
"""

import json
import subprocess
import sys
from pathlib import Path


def repo_root(start: Path) -> Path | None:
    for folder in [start, *start.parents]:
        if (folder / "DcpTool.sln").exists():
            return folder
    return None


def main() -> int:
    try:
        payload = json.load(sys.stdin)
    except json.JSONDecodeError:
        return 0
    tool_input = payload.get("tool_input") or {}
    file_path = tool_input.get("file_path") or (payload.get("tool_response") or {}).get("filePath")
    if not file_path or not file_path.lower().endswith(".cs"):
        return 0

    path = Path(file_path).resolve()
    root = repo_root(path.parent)
    if root is None or not path.exists():
        return 0
    relative = path.relative_to(root).as_posix()
    if relative.startswith("DCP-Tool/"):
        return 0

    result = subprocess.run(
        ["dotnet", "format", "whitespace", str(root), "--folder", "--include", relative],
        capture_output=True, text=True,
    )
    if result.returncode != 0:
        print(f"dotnet format failed for {relative}:\n{result.stdout}{result.stderr}", file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
