#!/usr/bin/env python3
"""Check or apply the stable fixture identifier mapping.

The default check scans the tracked top-level JSON fixtures and docs, not the
synthetic raw examples. Use --write with explicit paths for local scrubbing.
Generation itself always uses strict mapping through fixture_pipeline.py.
"""

import argparse
import json
import sys
from pathlib import Path

from fixture_pipeline import HERE, FixtureError, IdentifierRemapper, read_json

ROOT = HERE.parents[1]
TEXT_SUFFIXES = {".json", ".log", ".md", ".txt"}


def input_files(arguments):
    if not arguments:
        return sorted(HERE.glob("*.json")) + sorted((ROOT / "docs").rglob("*.md"))
    files = []
    for argument in arguments:
        path = argument.resolve()
        if path.is_dir():
            files.extend(p for p in path.rglob("*") if p.is_file() and p.suffix in TEXT_SUFFIXES)
        elif path.suffix not in TEXT_SUFFIXES:
            raise FixtureError(f"not a supported text input: {path}")
        else:
            files.append(path)
    return sorted(set(files))


def transform_text(remapper, path, original):
    if path.suffix.lower() != ".json":
        return remapper.apply_text(original)
    try:
        document = json.loads(original)
    except json.JSONDecodeError as exc:
        raise FixtureError(f"invalid JSON in {path}: {exc}") from exc
    updated = remapper.apply(document)
    if updated == document:
        return original
    return json.dumps(updated, indent=2, sort_keys=True, ensure_ascii=False) + "\n"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("paths", nargs="*", type=Path, help="explicit files or directories to process")
    parser.add_argument("--identifier-map", type=Path, default=HERE / "examples" / "identifier-map.json")
    parser.add_argument("--check", action="store_true", help="report differences without writing (default)")
    parser.add_argument("--write", action="store_true", help="rewrite the explicit input paths")
    parser.add_argument("--strict", action="store_true", help="fail on unmapped MACs and IPv4 addresses")
    args = parser.parse_args()
    if args.check and args.write:
        parser.error("--check and --write are mutually exclusive")
    if args.write and not args.paths:
        parser.error("--write requires explicit paths")

    try:
        remapper = IdentifierRemapper(read_json(args.identifier_map), strict=args.strict)
        changed = []
        for path in input_files(args.paths):
            original = path.read_text(encoding="utf-8")
            updated = transform_text(remapper, path, original)
            if updated == original:
                continue
            changed.append(path)
            print(path.relative_to(ROOT) if path.is_relative_to(ROOT) else path)
            if args.write:
                path.write_text(updated, encoding="utf-8", newline="\n")
        print(f"{len(changed)} file(s) {'rewritten' if args.write else 'would change'}", file=sys.stderr)
        return 1 if changed and not args.write else 0
    except (FixtureError, OSError) as exc:
        print(f"identifier check failed: {exc}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
