#!/usr/bin/env python3
"""Adversarial tests for the public fixture privacy scanner."""

import json
import unittest

from fixture_pipeline import HERE
from scan_fixture_privacy import PrivacyScanner


class FixturePrivacyTests(unittest.TestCase):
    def setUp(self):
        rules = json.loads((HERE / "privacy_allowlist.json").read_text(encoding="utf-8"))
        self.scanner = PrivacyScanner(rules)

    def test_documentation_protocol_and_local_values_are_safe(self):
        text = (
            "192.0.2.1 198.51.100.1 203.0.113.1 8.8.8.8 "
            "2001:db8::1 ::1 ff02::1 0.0.0.0 127.0.0.1 "
            "02:00:00:00:00:01 00:00:00:00:00:00 ff:ff:ff:ff:ff:ff"
        )
        self.assertEqual(self.scanner.scan_text(text, "docs/example.md"), [])

    def test_unknown_private_and_public_ips_are_rejected(self):
        findings = self.scanner.scan_text("192.168.1.10 8.8.4.5", "docs/example.md")
        self.assertEqual([finding[1:] for finding in findings], [
            ("IPv4", "192.168.1.10"),
            ("IPv4", "8.8.4.5"),
        ])

    def test_uppercase_bracketed_scoped_eui64_is_rejected(self):
        text = "http://[FE80::211:22FF:FE33:4401%ETH0]:8080/inform"
        findings = self.scanner.scan_text(text, "docs/example.md")
        self.assertEqual(len(findings), 1)
        self.assertEqual(findings[0][1], "IPv6")

    def test_unknown_separated_and_structured_bare_macs_are_rejected(self):
        separated = self.scanner.scan_text("peer=00:de:ad:be:ef:01", "docs/example.md")
        self.assertEqual(len(separated), 1)
        document = '{"serial":"00DEADBEEF01","bytes-r":13047.37465455981}'
        bare = self.scanner.scan_text(document, "tests/fixtures/new.json")
        self.assertEqual(len(bare), 1)
        self.assertEqual(bare[0][2], "00DEADBEEF01")
        log = self.scanner.scan_text("serial=00DEADBEEF01", "tests/fixtures/new.log")
        self.assertEqual(len(log), 1)

    def test_unallowlisted_access_point_identifiers_are_rejected(self):
        text = '{"addresses":["192.168.4.18","fe80::aabb:ccff:fedd:eeff/64"]}'
        findings = self.scanner.scan_text(text, "tests/fixtures/inform-u7-pro-xg-b.json")
        self.assertEqual({finding[1] for finding in findings}, {"IPv4", "IPv6"})

    def test_unallowlisted_switch_and_firmware_doc_identifiers_are_rejected(self):
        switch = self.scanner.scan_text(
            '{"addresses":["192.168.3.23","192.168.1.200"]}',
            "tests/fixtures/setparam-usw-aggregation-multivlan-static.json",
        )
        self.assertEqual(len(switch), 2)
        firmware = self.scanner.scan_text(
            "94:2a:6f:10:00:08 192.168.1.153",
            "docs/firmware-upgrades.md",
        )
        self.assertEqual({finding[1] for finding in firmware}, {"IPv4", "MAC"})

    def test_scrubbed_mac_and_raw_example_exceptions_still_work(self):
        scrubbed = self.scanner.scan_text(
            '{"peer":"28:70:4e:10:07:2f"}',
            "tests/fixtures/diagnostics-usxg24.json",
        )
        self.assertEqual(scrubbed, [])
        raw = self.scanner.scan_text(
            "192.168.50.11 198.18.50.1 00:11:22:33:44:01",
            "tests/fixtures/examples/base/inform-baseline.txt",
        )
        self.assertEqual(raw, [])

    def test_retired_identifier_hashes_are_rejected(self):
        import hashlib

        retired = "Private-Lab-Identifier"
        self.scanner.denied_token_hashes = {
            hashlib.sha256(retired.lower().encode()).hexdigest()
        }
        findings = self.scanner.scan_text(
            f'{{"ssid":"{retired}"}}', "tests/fixtures/new.json"
        )
        self.assertEqual([(item[1], item[2]) for item in findings], [
            ("retired identifier", hashlib.sha256(retired.lower().encode()).hexdigest()[:12])
        ])

    def test_firmware_version_is_not_an_ip_but_same_url_host_is(self):
        version = '{"bootrom_version":"usw-US_v1.1.1.2-g5cbd4e9c"}'
        self.assertEqual(self.scanner.scan_text(version, "tests/fixtures/new.json"), [])
        url = self.scanner.scan_text('{"url":"http://1.1.1.2:8080/inform"}', "tests/fixtures/new.json")
        self.assertEqual(len(url), 1)


if __name__ == "__main__":
    unittest.main()
