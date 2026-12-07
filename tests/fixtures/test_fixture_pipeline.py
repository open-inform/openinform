#!/usr/bin/env python3
"""Regression tests for the public fixture scrub and remap pipeline."""

import ipaddress
import json
import unittest
from pathlib import Path

from fixture_pipeline import (
    HERE,
    FixtureError,
    FixturePipeline,
    IdentifierRemapper,
    Scrubber,
    read_json,
)
from remap_identifiers import transform_text


class FixturePipelineTests(unittest.TestCase):
    def setUp(self):
        self.table = read_json(HERE / "examples" / "identifier-map.json")

    def test_multiline_cfg_secrets_are_scrubbed(self):
        scrubber = Scrubber({"literals": ["ExampleOnlyRadiusSecret"]})
        result = scrubber.apply({
            "system_cfg": (
                "unifi.key=ExampleOnlyAuthKey\n"
                "users.1.password=$6$synthetic-hash\n"
                "radius.1.secret=ExampleOnlyRadiusSecret\n"
            ),
        })
        cfg = result["system_cfg"]
        self.assertIn("unifi.key=<scrubbed-secret>", cfg)
        self.assertIn("users.1.password=<scrubbed-password-hash>", cfg)
        self.assertIn("radius.1.secret=<scrubbed-secret>", cfg)
        self.assertNotIn("ExampleOnly", cfg)
        self.assertNotIn("$6$", cfg)

    def test_device_fingerprints_are_pseudonymized(self):
        scrubber = Scrubber({})
        source = {
            "fingerprint": "SHA-1 AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD",
            "x_ssh_hostkey_fingerprint": "aa:bb:cc:dd:ee:ff:00:11:22:33:44:55:66:77:88:99",
        }
        result = scrubber.apply(source)
        self.assertEqual(result, scrubber.apply(source))
        self.assertTrue(result["fingerprint"].startswith("SHA-1 "))
        self.assertNotIn("AA:BB", result["fingerprint"])
        self.assertEqual(len(result["fingerprint"]), len(source["fingerprint"]))
        self.assertEqual(len(result["x_ssh_hostkey_fingerprint"]), len(source["x_ssh_hostkey_fingerprint"]))
        self.assertNotEqual(result["x_ssh_hostkey_fingerprint"], source["x_ssh_hostkey_fingerprint"])
        self.assertEqual(scrubber.apply({"fingerprint": "unexpected"})["fingerprint"],
                         "<scrubbed-fingerprint>")

    def test_bare_mac_uses_stable_local_mapping(self):
        result = IdentifierRemapper(self.table, strict=True).apply({
            "mac": "001122334401",
            "device_mac": "00:11:22:33:44:01",
        })
        self.assertEqual(result["mac"], "020000000001")
        self.assertEqual(result["device_mac"], "02:00:00:00:00:01")

    def test_unmapped_bare_mac_fails_closed(self):
        with self.assertRaisesRegex(FixtureError, "unmapped MAC"):
            IdentifierRemapper(self.table, strict=True).apply({"mac": "aabbccddeeff"})

    def test_unmapped_ip_fails_closed(self):
        with self.assertRaisesRegex(FixtureError, "unmapped IPv4"):
            IdentifierRemapper(self.table, strict=True).apply_text("ip=192.168.99.1")

    def test_netmasks_and_documentation_ips_are_allowed(self):
        source = "netmask=255.255.255.0 gateway=192.0.2.1"
        self.assertEqual(IdentifierRemapper(self.table, strict=True).apply_text(source), source)

    def test_uppercase_uuid_is_remapped(self):
        result = IdentifierRemapper(self.table, strict=True).apply_text(
            "00112233-4455-6677-8899-AABBCCDDEEFF")
        self.assertEqual(result, "00000000-0000-4000-8000-000000000001")

    def test_fake_mac_must_be_local_unicast(self):
        table = {"mac": {"001122334401": "001122334401"}}
        with self.assertRaisesRegex(FixtureError, "locally administered"):
            IdentifierRemapper(table, strict=True)

    def test_unknown_bare_mac_fails_closed_in_arbitrary_text(self):
        with self.assertRaisesRegex(FixtureError, "unmapped MAC"):
            IdentifierRemapper(self.table, strict=True).apply_text("serial=AABBCCDDEEFF")
        remapper = IdentifierRemapper(self.table, strict=False)
        self.assertEqual(remapper.apply_text("serial=AABBCCDDEEFF"), "serial=AABBCCDDEEFF")

    def test_json_is_remapped_after_decoding_escape_sequences(self):
        original = r'{"mac":"00\u003a11:22:33:44:01"}'
        updated = transform_text(IdentifierRemapper(self.table, strict=True), Path("input.json"), original)
        self.assertEqual(json.loads(updated), {"mac": "02:00:00:00:00:01"})

    def test_eui64_ipv6_uses_mapped_mac_in_urls_and_cidr_values(self):
        remapper = IdentifierRemapper(self.table, strict=True)
        url = "http://[FE80::211:22FF:FE33:4401%ETH0]:8080/inform"
        mapped_url = remapper.apply_text(url)
        self.assertTrue(mapped_url.startswith("http://[2001:db8:"))
        self.assertTrue(mapped_url.endswith(":0:ff:fe00:1]:8080/inform"))
        self.assertNotIn("ETH0", mapped_url)

        mapped_cidr = remapper.apply_text("FE80::211:22FF:FE33:4401/64")
        self.assertTrue(mapped_cidr.endswith(":0:ff:fe00:1/64"))
        address = ipaddress.IPv6Address(mapped_cidr.split("/", 1)[0])
        self.assertTrue(address in ipaddress.IPv6Network("2001:db8::/32"))

    def test_unmapped_eui64_has_actionable_error(self):
        with self.assertRaisesRegex(FixtureError, "unmapped EUI-64 MAC.*identifier map"):
            IdentifierRemapper(self.table, strict=True).apply_text("fe80::aabb:ccff:fedd:eeff/64")

    def test_other_ipv6_is_deterministic_and_safe_values_are_preserved(self):
        remapper = IdentifierRemapper(self.table, strict=True)
        source = "2001:4860:4860::8888%eth0/128"
        mapped = remapper.apply_text(source)
        self.assertEqual(mapped, remapper.apply_text(source))
        self.assertNotIn("2001:4860", mapped)
        self.assertNotIn("eth0", mapped)
        self.assertTrue(mapped.startswith("2001:db8:"))
        self.assertTrue(mapped.endswith("/128"))
        safe = "2001:DB8::1%eth0/64 ::1 ff02::1"
        self.assertEqual(remapper.apply_text(safe), safe)

    def test_map_rejects_duplicate_normalized_sources_and_targets(self):
        cases = {
            "mac source": {"mac": {"00:11:22:33:44:01": "020000000001", "001122334401": "020000000002"}},
            "mac target": {"mac": {"001122334401": "020000000001", "001122334402": "020000000001"}},
            "network source": {"net24": {"192.168.50": "192.0.2", "192.168.50.0/24": "198.51.100"}},
            "network target": {"net24": {"192.168.50": "192.0.2", "192.168.51": "192.0.2"}},
            "oid source": {"oid": {"0123456789ABCDEF01234567": "000000000000000000000001", "0123456789abcdef01234567": "000000000000000000000002"}},
            "oid target": {"oid": {"0123456789abcdef01234567": "000000000000000000000001", "1123456789abcdef01234567": "000000000000000000000001"}},
            "uuid source": {"uuid": {"00112233-4455-6677-8899-AABBCCDDEEFF": "00000000-0000-4000-8000-000000000001", "00112233-4455-6677-8899-aabbccddeeff": "00000000-0000-4000-8000-000000000002"}},
            "uuid target": {"uuid": {"00112233-4455-6677-8899-aabbccddeeff": "00000000-0000-4000-8000-000000000001", "10112233-4455-6677-8899-aabbccddeeff": "00000000-0000-4000-8000-000000000001"}},
            "name source": {"name": {"ExampleAdmin": "admin", "exampleadmin": "operator"}},
        }
        for label, table in cases.items():
            with self.subTest(label=label), self.assertRaisesRegex(FixtureError, "duplicate"):
                IdentifierRemapper(table, strict=True)

    def test_network_targets_are_unique_documentation_networks(self):
        with self.assertRaisesRegex(FixtureError, "RFC5737"):
            IdentifierRemapper({"net24": {"192.168.50": "192.168.1"}}, strict=True)
        with self.assertRaisesRegex(FixtureError, "must differ"):
            IdentifierRemapper({"net24": {"192.0.2": "192.0.2"}}, strict=True)

    def test_name_sort_is_total_and_deterministic(self):
        remapper = IdentifierRemapper({"name": {"b": "B", "A": "A", "C": "C"}}, strict=True)
        self.assertEqual([source for source, _ in remapper.names], ["A", "b", "C"])

    def test_manifest_capture_paths_cannot_escape_bundle(self):
        pipeline = FixturePipeline(
            HERE / "examples" / "base",
            HERE / "examples" / "generated" / "base",
            check=True,
        )
        with self.assertRaisesRegex(FixtureError, "inside its bundle"):
            pipeline.capture_path("../identifier-map.json")


if __name__ == "__main__":
    unittest.main()
