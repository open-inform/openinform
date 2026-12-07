#!/usr/bin/env python3
"""Regenerate the public UniFi 200 example, or process a local raw bundle."""

import sys

from build_fixtures import main


if __name__ == "__main__":
    sys.exit(main("unifi200"))
