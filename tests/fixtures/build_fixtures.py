#!/usr/bin/env python3
"""Build deterministic fixtures from a manifest and sanitized example captures.

With no arguments this regenerates the tracked base example. For local raw
intake, pass both --captures and --output; raw captures and their private
identifier map must remain under the ignored tests/fixtures/fixcaps/ tree.
"""

import argparse
import sys
from pathlib import Path

from fixture_pipeline import HERE, FixtureError, FixturePipeline


def main(default_bundle="base"):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--captures", type=Path, help="capture bundle containing capture-sources.json")
    parser.add_argument("--output", type=Path, help="directory for generated JSON fixtures")
    parser.add_argument("--identifier-map", type=Path, help="override the manifest's identifier map")
    parser.add_argument("--check", action="store_true", help="compare output without writing files")
    args = parser.parse_args()

    if args.captures is None:
        captures = HERE / "examples" / default_bundle
        output = args.output or HERE / "examples" / "generated" / default_bundle
    else:
        if args.output is None:
            parser.error("--output is required with --captures")
        captures = args.captures
        output = args.output

    try:
        return FixturePipeline(captures, output, args.identifier_map, args.check).run()
    except (FixtureError, OSError, KeyError) as exc:
        print(f"fixture generation failed: {exc}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
