#!/usr/bin/env python3
"""Scan public fixtures and docs for non-documentation IP and MAC identifiers.

This check complements secret scanning and manual review. It cannot establish
that a locally administered MAC or a documentation address is synthetic.
"""

import argparse
import hashlib
import ipaddress
import json
import re
import sys
from pathlib import Path, PurePosixPath

from fixture_pipeline import (
    BARE_RE,
    DOCUMENTATION_NET6,
    DOCUMENTATION_NETS,
    HERE,
    IP_RE,
    IPV6_RE,
    KEEP_MACS,
    MAC_RE,
    MAC_VALUE_KEYS,
    FixtureError,
    normalize_mac,
)

ROOT = HERE.parents[1]
TEXT_SUFFIXES = {".json", ".log", ".md", ".txt"}
BARE_MAC_KEYS = MAC_VALUE_KEYS | {"serial"}
BARE_MAC_TEXT_RE = re.compile(
    r"(?i)\b(?:mac(?:_address)?|device_mac|hwaddr|hw_addr|serial)\s*[=:]\s*"
    r"(?P<mac>[0-9A-Fa-f]{12})\b")
TOKEN_RE = re.compile(r"[A-Za-z0-9_.:-]{4,}")


class PrivacyScanner:
    def __init__(self, rules):
        self.rules = rules
        self.denied_token_hashes = set(rules.get("denied_token_sha256", []))
        self.network_rules = {"ipv4": [], "ipv6": []}
        for kind in self.network_rules:
            for rule in rules.get(kind, []):
                for value in rule["values"]:
                    self.network_rules[kind].append((ipaddress.ip_network(value), rule))

    @staticmethod
    def path_matches(rule, path):
        candidate = PurePosixPath(path)
        if "paths" in rule and not any(candidate.match(pattern) for pattern in rule["paths"]):
            return False
        return not any(candidate.match(pattern) for pattern in rule.get("exclude", []))

    def allowed_ip(self, kind, address, path):
        return any(
            address in network and self.path_matches(rule, path)
            for network, rule in self.network_rules[kind]
        )

    def allowed_mac(self, value, path):
        for rule in self.rules.get("mac", []):
            if not self.path_matches(rule, path):
                continue
            if value in rule.get("values", []):
                return True
            if "pattern" in rule and re.fullmatch(rule["pattern"], value):
                return True
        return False

    @staticmethod
    def safe_ipv4(address):
        try:
            ipaddress.ip_network(f"0.0.0.0/{address}")
            is_netmask = True
        except ValueError:
            is_netmask = False
        return (
            address.is_unspecified
            or address.is_loopback
            or address.is_link_local
            or address.is_multicast
            or is_netmask
            or any(address in network for network in DOCUMENTATION_NETS)
        )

    @staticmethod
    def safe_ipv6(address):
        return (
            address in DOCUMENTATION_NET6
            or address.is_unspecified
            or address.is_loopback
            or address.is_multicast
        )

    def safe_mac(self, value, path):
        first_octet = int(value[:2], 16)
        local_unicast = bool(first_octet & 2) and not first_octet & 1
        return value in KEEP_MACS or local_unicast or self.allowed_mac(value, path)

    def scan_text(self, text, path):
        findings = set()

        def add(match, kind, value):
            line = text.count("\n", 0, match.start()) + 1
            findings.add((line, kind, value))

        for match in TOKEN_RE.finditer(text):
            token_hash = hashlib.sha256(match.group(0).lower().encode()).hexdigest()
            if token_hash in self.denied_token_hashes:
                add(match, "retired identifier", token_hash[:12])

        for match in IPV6_RE.finditer(text):
            try:
                address = ipaddress.IPv6Address(match.group("address"))
            except ValueError:
                continue
            if not self.safe_ipv6(address) and not self.allowed_ip("ipv6", address, path):
                add(match, "IPv6", match.group(0))

        for match in IP_RE.finditer(text):
            version = text[max(0, match.start() - 1):]
            if re.match(r"[vV]\d+(?:\.\d+){3}-g[0-9A-Fa-f]+", version):
                continue
            try:
                address = ipaddress.IPv4Address(match.group(0))
            except ValueError:
                continue
            if not self.safe_ipv4(address) and not self.allowed_ip("ipv4", address, path):
                add(match, "IPv4", match.group(0))

        for match in MAC_RE.finditer(text):
            value = normalize_mac(match.group(0))
            if not self.safe_mac(value, path):
                add(match, "MAC", match.group(0))

        for match in BARE_MAC_TEXT_RE.finditer(text):
            value = normalize_mac(match.group("mac"))
            if not self.safe_mac(value, path):
                add(match, "MAC", match.group("mac"))

        if PurePosixPath(path).suffix == ".json":
            document = json.loads(text)

            def walk(value):
                if isinstance(value, dict):
                    for key, child in value.items():
                        if key.lower() in BARE_MAC_KEYS and isinstance(child, str):
                            yield child
                        yield from walk(child)
                elif isinstance(value, list):
                    for child in value:
                        yield from walk(child)

            for raw in walk(document):
                if not (MAC_RE.fullmatch(raw) or BARE_RE.fullmatch(raw)):
                    continue
                value = normalize_mac(raw)
                if self.safe_mac(value, path):
                    continue
                offset = text.find(raw)
                line = text.count("\n", 0, offset) + 1 if offset >= 0 else 1
                findings.add((line, "MAC", raw))

        return sorted(findings)


def relative_name(path):
    try:
        return path.resolve().relative_to(ROOT).as_posix()
    except ValueError:
        return path.resolve().as_posix()


def input_files(arguments):
    if arguments:
        files = []
        for argument in arguments:
            path = argument.resolve()
            if path.is_dir():
                files.extend(
                    candidate for candidate in path.rglob("*")
                    if candidate.is_file() and candidate.suffix in TEXT_SUFFIXES
                )
            elif path.suffix not in TEXT_SUFFIXES:
                raise FixtureError(f"not a supported text input: {path}")
            else:
                files.append(path)
        return sorted(set(files))

    files = [
        path for path in HERE.rglob("*")
        if path.is_file()
        and path.suffix in TEXT_SUFFIXES
        and path.name != "privacy_allowlist.json"
        and "fixcaps" not in path.parts
        and "__pycache__" not in path.parts
    ]
    files.extend(path for path in (ROOT / "docs").rglob("*.md") if path.is_file())
    return sorted(files)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("paths", nargs="*", type=Path, help="explicit files or directories to scan")
    parser.add_argument("--allowlist", type=Path, default=HERE / "privacy_allowlist.json")
    args = parser.parse_args()
    try:
        rules = json.loads(args.allowlist.read_text(encoding="utf-8"))
        scanner = PrivacyScanner(rules)
        findings = []
        for path in input_files(args.paths):
            name = relative_name(path)
            text = path.read_text(encoding="utf-8")
            findings.extend((name, *finding) for finding in scanner.scan_text(text, name))
    except (FixtureError, OSError, ValueError, KeyError) as exc:
        print(f"privacy scan failed: {exc}", file=sys.stderr)
        return 2

    for path, line, kind, value in findings:
        print(f"{path}:{line}: disallowed {kind} identifier: {value}")
    print(f"{len(findings)} disallowed identifier(s)", file=sys.stderr)
    return 1 if findings else 0


if __name__ == "__main__":
    sys.exit(main())
