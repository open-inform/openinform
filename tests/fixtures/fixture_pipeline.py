#!/usr/bin/env python3
"""Shared scrub, remap, and deterministic output support for fixture builders."""

import ipaddress
import json
import re
from pathlib import Path

HERE = Path(__file__).resolve().parent

SCRUB_KEYS = {
    "anon_id", "hash_id", "guest_token", "stream_token",
    "x_authkey", "_authkey", "authkey", "password", "passphrase",
    "x_passphrase", "x_iapp_key", "syslog_key", "secret", "token",
    "x_ssh_hostkey", "x_vwirekey", "private_preshared_keys", "sae_psk",
}
FINGERPRINT_KEYS = {"fingerprint", "x_ssh_hostkey_fingerprint"}
SCRUB_CFG_KEYS = [
    r"authkey", r"x_authkey", r"unifi\.key", r"unifi\.reporterid",
    r"unifi\.anonymous_controller_id", r"unifi\.anonymous_site_id",
    r"switch\.wevent\.key", r"syslog\.remote\.key", r"mesh\.psk",
    r"aaa\.\d+\.wpa\.psk", r"aaa\.\d+\.sae\.psk\.\d+\.psk",
    r"aaa\.\d+\.iapp_key", r"radius\.\d+\.secret",
]
CFG_RE = re.compile(r"^(" + "|".join(SCRUB_CFG_KEYS) + r")=.*$")
USER_PW_RE = re.compile(r"^(users\.\d+\.password)=.*$")
UUID_KEYS = {"anonymous_controller_id", "anonymous_site_id", "reporterid"}

MAC_RE = re.compile(
    r"(?<![0-9A-Fa-f:-])(?:[0-9A-Fa-f]{2}([:-]))"
    r"(?:[0-9A-Fa-f]{2}\1){4}[0-9A-Fa-f]{2}(?![0-9A-Fa-f:-])")
BARE_RE = re.compile(r"(?<![0-9A-Fa-f-])[0-9A-Fa-f]{12}(?![0-9A-Fa-f-])")
IP_RE = re.compile(r"(?<![\d.])(?:\d{1,3}\.){3}\d{1,3}(?![\d.])")
IPV6_RE = re.compile(r"""
    (?<![0-9A-Fa-f:.])
    (?P<address>
        (?:[0-9A-Fa-f]{1,4}:){7}[0-9A-Fa-f]{1,4}
        |(?:[0-9A-Fa-f]{1,4}:){1,7}:
        |(?:[0-9A-Fa-f]{1,4}:){1,6}:[0-9A-Fa-f]{1,4}
        |(?:[0-9A-Fa-f]{1,4}:){1,5}(?::[0-9A-Fa-f]{1,4}){1,2}
        |(?:[0-9A-Fa-f]{1,4}:){1,4}(?::[0-9A-Fa-f]{1,4}){1,3}
        |(?:[0-9A-Fa-f]{1,4}:){1,3}(?::[0-9A-Fa-f]{1,4}){1,4}
        |(?:[0-9A-Fa-f]{1,4}:){1,2}(?::[0-9A-Fa-f]{1,4}){1,5}
        |[0-9A-Fa-f]{1,4}:(?::[0-9A-Fa-f]{1,4}){1,6}
        |:(?::[0-9A-Fa-f]{1,4}){1,7}
        |::
    )
    (?P<zone>%[0-9A-Za-z_.-]+)?
    (?P<prefix>/[0-9]{1,3})?
    (?![0-9A-Fa-f:.])
""", re.VERBOSE)
OID_RE = re.compile(r"(?<![0-9a-f])[0-9a-f]{24}(?![0-9a-f])", re.IGNORECASE)
UUID_RE = re.compile(
    r"\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b",
    re.IGNORECASE)
MAC_VALUE_KEYS = {"mac", "mac_address", "device_mac", "hwaddr", "hw_addr"}
DOCUMENTATION_NETS = [
    ipaddress.ip_network(n)
    for n in ("192.0.2.0/24", "198.51.100.0/24", "203.0.113.0/24")
]
DOCUMENTATION_NET6 = ipaddress.ip_network("2001:db8::/32")
KEEP_MACS = {"000000000000", "ffffffffffff"}


class FixtureError(ValueError):
    pass


def read_json(path):
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except FileNotFoundError as exc:
        raise FixtureError(f"missing input: {path}") from exc
    except json.JSONDecodeError as exc:
        raise FixtureError(f"invalid JSON in {path}: {exc}") from exc


def fake_hex(seed, length):
    import hashlib
    return hashlib.sha256(("openinform-fixture:" + seed).encode()).hexdigest()[:length]


def normalize_mac(value):
    normalized = value.replace(":", "").replace("-", "").lower()
    if not re.fullmatch(r"[0-9a-f]{12}", normalized):
        raise FixtureError(f"invalid MAC in identifier map: {value}")
    return normalized


def validate_net24(value):
    candidate = value if "/" in value else value + ".0/24"
    try:
        network = ipaddress.ip_network(candidate, strict=True)
    except ValueError as exc:
        raise FixtureError(f"invalid /24 in identifier map: {value}") from exc
    if network.version != 4 or network.prefixlen != 24:
        raise FixtureError(f"invalid /24 in identifier map: {value}")
    return str(network.network_address).rsplit(".", 1)[0]


def normalize_oid(value):
    normalized = value.lower()
    if not re.fullmatch(r"[0-9a-f]{24}", normalized):
        raise FixtureError(f"invalid object ID in identifier map: {value}")
    return normalized


def normalize_uuid(value):
    normalized = value.lower()
    if not UUID_RE.fullmatch(normalized):
        raise FixtureError(f"invalid UUID in identifier map: {value}")
    return normalized


class Scrubber:
    def __init__(self, rules):
        self.literals = sorted(rules.get("literals", []), key=len, reverse=True)
        if any(len(value) < 4 for value in self.literals):
            raise FixtureError("scrub literals must contain at least four characters")

    def scrub_cfg_line(self, line):
        if CFG_RE.match(line):
            key = line.split("=", 1)[0]
            return f"{key}=<scrubbed-secret>"
        match = USER_PW_RE.match(line)
        if match:
            return f"{match.group(1)}=<scrubbed-password-hash>"
        return line

    def scrub_fingerprint(self, value):
        if not value.strip():
            return value
        prefix, separator, fingerprint = value.rpartition(" ")
        if separator:
            prefix += separator
        else:
            prefix, fingerprint = "", value
        if not re.fullmatch(r"[0-9A-Fa-f]{2}(?::[0-9A-Fa-f]{2}){7,31}", fingerprint):
            return "<scrubbed-fingerprint>"
        digits = fingerprint.replace(":", "")
        fake = fake_hex("fingerprint:" + value, len(digits))
        return prefix + ":".join(fake[index:index + 2] for index in range(0, len(fake), 2))

    def apply(self, obj):
        if isinstance(obj, dict):
            out = {}
            for key, value in obj.items():
                if key.lower() in SCRUB_KEYS:
                    out[key] = value if isinstance(value, bool) else "<scrubbed-secret>"
                elif key.lower() in FINGERPRINT_KEYS and isinstance(value, str):
                    out[key] = self.scrub_fingerprint(value)
                elif key in UUID_KEYS and isinstance(value, str):
                    out[key] = "<scrubbed-uuid>"
                else:
                    out[key] = self.apply(value)
            return out
        if isinstance(obj, list):
            return [self.apply(value) for value in obj]
        if isinstance(obj, str):
            value = "\n".join(self.scrub_cfg_line(line) for line in obj.split("\n"))
            for literal in self.literals:
                value = value.replace(literal, "<scrubbed-literal>")
            return value
        return obj


class IdentifierRemapper:
    def __init__(self, table, strict=False):
        self.strict = strict

        def mappings(section, normalizer):
            result = {}
            targets = {}
            for raw_source, raw_target in table.get(section, {}).items():
                source = normalizer(raw_source)
                target = normalizer(raw_target)
                if source in result:
                    raise FixtureError(f"duplicate normalized {section} source: {raw_source}")
                if target in targets:
                    raise FixtureError(
                        f"duplicate {section} target: {raw_target} (also used by {targets[target]})")
                result[source] = target
                targets[target] = raw_source
            return result

        self.mac = mappings("mac", normalize_mac)
        for source, target in self.mac.items():
            first_octet = int(target[:2], 16)
            if first_octet & 1 or not first_octet & 2:
                raise FixtureError(f"fake MAC for {source} must be locally administered and unicast")
        self.fake_macs = set(self.mac.values())
        self.net24 = mappings("net24", validate_net24)
        for source, target in self.net24.items():
            network = ipaddress.ip_network(target + ".0/24")
            if not any(network == allowed for allowed in DOCUMENTATION_NETS):
                raise FixtureError(f"fake /24 for {source} must be an RFC5737 documentation network")
            if source == target:
                raise FixtureError(f"source and target /24 must differ: {source}")
        self.fake_nets = set(self.net24.values())
        self.oid = mappings("oid", normalize_oid)
        self.uuid = mappings("uuid", normalize_uuid)
        self.fake_ids = set(self.oid.values()) | set(self.uuid.values())

        names = {}
        for source, target in table.get("name", {}).items():
            normalized = source.casefold()
            if not normalized:
                raise FixtureError("name sources must not be empty")
            if normalized in names:
                raise FixtureError(f"duplicate case-insensitive name source: {source}")
            names[normalized] = (source, target)
        self.names = sorted(names.values(), key=lambda pair: (-len(pair[0]), pair[0].casefold(), pair[0]))

    def mac12(self, value):
        value = value.lower()
        if value in KEEP_MACS or value in self.fake_macs:
            return value
        if value in self.mac:
            return self.mac[value]
        if self.strict:
            raise FixtureError(f"unmapped MAC address: {value}; add it to the local identifier map")
        return value

    def sub_mac(self, match):
        source = match.group(0)
        separator = match.group(1)
        result = self.mac12(source.replace(separator, ""))
        result = separator.join(result[i:i + 2] for i in range(0, 12, 2))
        return result.upper() if source.isupper() else result

    def sub_bare(self, match):
        source = match.group(0)
        result = self.mac12(source)
        return result.upper() if source.isupper() else result

    def sub_ip(self, match):
        source = match.group(0)
        try:
            address = ipaddress.ip_address(source)
        except ValueError:
            return source
        net24, host = source.rsplit(".", 1)
        if net24 in self.net24:
            return f"{self.net24[net24]}.{host}"
        if net24 in self.fake_nets:
            return source
        try:
            ipaddress.ip_network(f"0.0.0.0/{source}")
            is_netmask = True
        except ValueError:
            is_netmask = False
        if (address.is_unspecified or address.is_loopback or address.is_link_local
                or address.is_multicast or is_netmask
                or any(address in network for network in DOCUMENTATION_NETS)):
            return source
        if self.strict:
            raise FixtureError(f"unmapped IPv4 address: {source}; add its /24 to the local identifier map")
        return source

    def sub_ipv6(self, match):
        source = match.group("address")
        try:
            address = ipaddress.IPv6Address(source)
            prefix = int(match.group("prefix")[1:]) if match.group("prefix") else None
            if prefix is not None and prefix > 128:
                raise ValueError("prefix length exceeds 128")
        except ValueError as exc:
            if self.strict:
                raise FixtureError(f"invalid IPv6 address or prefix: {match.group(0)}") from exc
            return match.group(0)
        if (address in DOCUMENTATION_NET6 or address.is_unspecified
                or address.is_loopback or address.is_multicast):
            return match.group(0)

        suffix = match.group("prefix") or ""
        interface = int(address) & ((1 << 64) - 1)
        interface_bytes = interface.to_bytes(8, "big")
        is_eui64 = interface_bytes[3:5] == b"\xff\xfe"
        if is_eui64:
            source_mac = (
                bytes([interface_bytes[0] ^ 2]) + interface_bytes[1:3] + interface_bytes[5:]
            ).hex()
            if source_mac not in self.mac and source_mac not in self.fake_macs:
                if self.strict:
                    raise FixtureError(
                        f"unmapped EUI-64 MAC: {source_mac}; add it to the local identifier map")
                return match.group(0)
            mapped_mac = bytes.fromhex(self.mac12(source_mac))
            mapped_interface = (
                bytes([mapped_mac[0] ^ 2]) + mapped_mac[1:3] + b"\xff\xfe" + mapped_mac[3:]
            )
            network = ipaddress.ip_network(f"{address}/64", strict=False)
            fake_prefix = fake_hex("ipv6-network:" + str(network), 8)
            mapped = int(DOCUMENTATION_NET6.network_address) + (int(fake_prefix, 16) << 64)
            mapped += int.from_bytes(mapped_interface, "big")
            return str(ipaddress.IPv6Address(mapped)) + suffix

        if not self.strict:
            return match.group(0)
        fake_host = int(fake_hex("ipv6-address:" + str(address), 24), 16)
        mapped = int(DOCUMENTATION_NET6.network_address) + fake_host
        return str(ipaddress.IPv6Address(mapped)) + suffix

    def sub_oid(self, match):
        source = match.group(0).lower()
        if source in self.fake_ids:
            return source
        if source in self.oid:
            return self.oid[source]
        return fake_hex(source, 24) if self.strict else source

    def sub_uuid(self, match):
        source = match.group(0).lower()
        if source in self.fake_ids:
            return source
        if source in self.uuid:
            return self.uuid[source]
        if not self.strict:
            return source
        value = fake_hex(source, 32)
        return f"{value[:8]}-{value[8:12]}-{value[12:16]}-{value[16:20]}-{value[20:]}"

    def apply_text(self, text):
        text = IPV6_RE.sub(self.sub_ipv6, text)
        text = MAC_RE.sub(self.sub_mac, text)
        text = BARE_RE.sub(self.sub_bare, text)
        text = UUID_RE.sub(self.sub_uuid, text)
        text = OID_RE.sub(self.sub_oid, text)
        text = IP_RE.sub(self.sub_ip, text)
        for source, target in self.names:
            text = re.sub(re.escape(source), target, text, flags=re.IGNORECASE)
        return text

    def apply(self, obj):
        if isinstance(obj, dict):
            out = {}
            for key, value in obj.items():
                if (key.lower() in MAC_VALUE_KEYS and isinstance(value, str)
                        and re.fullmatch(r"[0-9A-Fa-f]{12}", value)):
                    replaced = self.mac12(value)
                    out[key] = replaced.upper() if value.isupper() else replaced
                else:
                    out[key] = self.apply(value)
            return out
        if isinstance(obj, list):
            return [self.apply(value) for value in obj]
        return self.apply_text(obj) if isinstance(obj, str) else obj


class FixturePipeline:
    def __init__(self, captures, output, identifier_map=None, check=False):
        self.captures = captures.resolve()
        self.output = output.resolve()
        self.check = check
        self.manifest = read_json(self.captures / "capture-sources.json")
        self.capture = self.manifest.get("capture", {})
        self.scrubber = Scrubber(self.manifest.get("scrub", {}))
        map_path = identifier_map or self.manifest.get("identifier_map", "../identifier-map.json")
        map_path = Path(map_path)
        if not map_path.is_absolute():
            map_path = self.captures / map_path
        self.remapper = IdentifierRemapper(read_json(map_path), strict=True)
        self.changed = []

    def capture_path(self, name):
        path = Path(name)
        if path.is_absolute() or ".." in path.parts:
            raise FixtureError(f"capture path must stay inside its bundle: {name}")
        return self.captures / path

    def load(self, name):
        return read_json(self.capture_path(name))

    def metadata(self, device, source, note=None):
        result = dict(self.capture)
        result.update({"device_mac": device["mac"], "source": source})
        if note:
            result["note"] = note
        return result

    def document(self, job):
        kind = job["type"]
        device = self.manifest["devices"][job["device"]]
        if kind == "inform" and job.get("source") == "log":
            prefix = f"device[{device['mac']}] inform: "
            for line in self.capture_path(device["inform_log"]).read_text(encoding="utf-8").splitlines():
                index = line.find(prefix)
                if index >= 0:
                    payload = json.loads(line[index + len(prefix):])
                    return {
                        "_capture": self.metadata(device, "inform request log - inform REQUEST payload", job.get("note")),
                        "inform": payload,
                    }
            raise FixtureError(f"no inform for {device['mac']} in {device['inform_log']}")

        stage = device["stages"][job["stage"]]
        raw = self.load(stage)
        if kind == "setparam":
            return {
                "_capture": self.metadata(
                    device,
                    "GET /diag/s/default/device/<mac> -> expected_system_cfg + mgmt",
                    job.get("note")),
                "system_cfg": "\n".join(raw["expected_system_cfg"]) + "\n",
                "mgmt_cfg": "\n".join(raw["mgmt"]) + "\n",
            }
        if kind == "diagnostics":
            return {
                "_capture": self.metadata(
                    device, f"GET /diag/s/default/device/{device['mac']}", job.get("note")),
                "diagnostics": raw,
            }
        if kind == "inform":
            payload = raw.get("last_inform") or {}
            if not payload:
                raise FixtureError(f"no last_inform for {device['mac']} in {stage}")
            return {
                "_capture": self.metadata(
                    device, "GET /diag/s/default/device/<mac> -> last_inform", job.get("note")),
                "inform": payload,
            }
        raise FixtureError(f"unknown fixture job type: {kind}")

    def write(self, name, data):
        destination = self.output / name
        rendered = json.dumps(data, indent=2, sort_keys=True) + "\n"
        current = destination.read_text(encoding="utf-8") if destination.exists() else None
        if current != rendered:
            self.changed.append(name)
        if self.check:
            print(f"{'DIFF' if current != rendered else 'OK'} {destination}")
            return
        destination.parent.mkdir(parents=True, exist_ok=True)
        destination.write_text(rendered, encoding="utf-8", newline="\n")
        print(f"wrote {destination} ({destination.stat().st_size} bytes)")

    def run(self):
        for job in self.manifest["jobs"]:
            document = self.remapper.apply(self.scrubber.apply(self.document(job)))
            self.write(job["output"], document)
        if self.check and self.changed:
            print(f"{len(self.changed)} generated fixture(s) differ")
            return 1
        print(f"{len(self.manifest['jobs'])} fixture(s) {'match' if self.check else 'generated'}")
        return 0
