# Fixture development

This directory contains the scrubbed golden fixtures used by the .NET tests
and a complete synthetic example of the generation pipeline. Python 3.9 or
newer is sufficient; the scripts use only the standard library.

## Public deterministic check

Run from the repository root:

```sh
python3 -m unittest discover -s tests/fixtures -p 'test_*.py'
python3 tests/fixtures/build_fixtures.py --check
python3 tests/fixtures/build_unifi24_fixtures.py --check
python3 tests/fixtures/build_unifi200_fixtures.py --check
python3 tests/fixtures/remap_identifiers.py --check
python3 tests/fixtures/scan_fixture_privacy.py
```

The unit tests cover secret scrubbing, strict identifier handling, stable
mappings, capture-path containment, and adversarial privacy cases. The next
three commands regenerate 15 fixtures in memory and compare them byte-for-byte
with `examples/generated/`. They do not write files in check mode. The remap
check verifies that identifiers in the public example map have not leaked into
the top-level JSON fixtures or documentation. The privacy scan performs a
separate check for disallowed IP and MAC identifiers.

Run the builders without `--check` after intentionally changing an example
input, rule, or manifest. Review the resulting diff before committing both the
input and generated output.

## Layout

- `inform-*.json`, `setparam-*.json`, and `diagnostics-*.json` are the golden
  fixtures consumed by tests. Their existing contents are preserved.
- `examples/base/`, `examples/unifi24/`, and `examples/unifi200/` contain
  synthetic controller inputs and a `capture-sources.json` manifest for each
  capture family.
- `examples/identifier-map.json` is the stable public mapping used by all
  three examples. Every value is synthetic.
- `examples/generated/` contains the expected scrubbed output.
- `fixture_pipeline.py` implements secret scrubbing, identifier replacement,
  manifest processing, and deterministic JSON formatting.
- `scan_fixture_privacy.py` and `privacy_allowlist.json` implement the public
  identifier scan and its explicit, path-scoped exceptions.
- `fixcaps/` is ignored by git. Use it for local raw captures and private
  mapping files. It is not needed by the public examples or tests.

The examples exercise inform logs, diagnostics documents, `last_inform`,
`expected_system_cfg`, `mgmt`, secret fields, multiline secret scrubbing,
MAC and IP remapping, names, object IDs, and UUIDs. They are deliberately
small; they test the pipeline and are not substitutes for the model-specific
golden fixtures.

## Manifest format

A capture bundle is a directory containing `capture-sources.json` plus the
files it names. Paths in `devices` must stay inside that bundle.

```json
{
  "identifier_map": "../identifier-map.json",
  "capture": {
    "controller_version": "example-version",
    "capture_date": "not applicable (synthetic)",
    "site": "default"
  },
  "scrub": {
    "literals": ["ExampleOnlySecret"]
  },
  "devices": {
    "example-device": {
      "mac": "00:11:22:33:44:01",
      "inform_log": "inform.txt",
      "stages": {
        "baseline": "diag-baseline.json"
      }
    }
  },
  "jobs": [
    {
      "type": "setparam",
      "device": "example-device",
      "stage": "baseline",
      "output": "setparam-example-baseline.json"
    }
  ]
}
```

`capture` is copied into each output's `_capture` object. `devices` maps a
local name to its source MAC, optional inform log, and named diagnostics
files. `jobs` determines exactly which files are produced:

- `setparam` joins `expected_system_cfg` and `mgmt` into the two configuration
  strings. It requires `device` and `stage`.
- `diagnostics` preserves the complete diagnostics document. It requires
  `device` and `stage`.
- `inform` reads `last_inform` from the named stage. Set `"source": "log"` to
  read the device's first matching payload from `inform_log` instead; this
  form does not need `stage`.

Every job requires an `output` file name. `note` is optional. Output keys are
sorted, indentation is two spaces, and files end with one newline.

## Identifier map

The map has five sections:

```json
{
  "mac": {"001122334401": "020000000001"},
  "net24": {"192.168.50": "192.0.2"},
  "oid": {"0123456789abcdef01234567": "000000000000000000000001"},
  "uuid": {"00112233-4455-6677-8899-aabbccddeeff": "00000000-0000-4000-8000-000000000001"},
  "name": {"ExampleAdmin": "admin"}
}
```

MAC keys may use colons, hyphens, or bare hex. Fake MACs must be unicast and
locally administered. IP mappings preserve the host octet and map the source
`/24` to one of the three RFC5737 documentation `/24` networks. Sources and
targets must differ, targets must be unique, and duplicate normalized sources
are rejected for every identifier type. Names are replaced case-insensitively
using a total deterministic sort. Unmapped UUIDs and 24-hex object IDs receive
deterministic hashes.

Generation fails on an unmapped MAC or non-special IPv4 address. Unspecified,
loopback, link-local, multicast, netmask, and documentation IPv4 addresses are
allowed. Broadcast MACs are preserved. Strict arbitrary-text processing also
fails on unknown bare 12-hex MACs; UUID and object-ID boundaries prevent false
matches. JSON input is decoded and traversed structurally before remapping.

IPv6 documentation, unspecified, loopback, and multicast values are preserved.
Other IPv6 values are mapped deterministically into `2001:db8::/32`, including
bracketed URLs, uppercase input, CIDR suffixes, and zone identifiers. Zones are
omitted from rewritten addresses. EUI-64 interface identifiers require the
embedded MAC in the map and are rebuilt from its mapped target; an unmapped
EUI-64 MAC is an actionable error.

This fail-closed behavior is intentional: add mappings to the local map rather
than disabling it.

`scrub.literals` contains exact secret strings that can occur under arbitrary
keys. Keep real literals only in a private manifest under `fixcaps/`. The
pipeline also scrubs known JSON secret keys and `key=value` configuration
lines, including multiline `system_cfg` and `mgmt_cfg` values.

## Local raw capture intake

1. Create `tests/fixtures/fixcaps/<bundle>/`. Do not use a tracked directory
   for unsanitized captures, credentials, or private identifier maps.
2. Copy a public manifest as a starting point. Replace its devices, stages,
   jobs, scrub literals, and identifier map with local values.
3. Add raw diagnostics JSON and, when available, the inform request log. The
   diagnostics fields are documented in `docs/protocol/11-system-cfg.md`.
4. Generate into a local review directory first:

```sh
python3 tests/fixtures/build_fixtures.py \
  --captures tests/fixtures/fixcaps/<bundle> \
  --output tests/fixtures/fixcaps/review
```

5. Inspect every generated file for secrets, customer names, addresses,
   tokens, and identifiers. Automated scrubbing does not replace this review.
6. Only after that review, generate the intended fixtures into
   `tests/fixtures/` or copy the reviewed JSON there. Never use `git add -f`
   on `fixcaps/`.
7. Run the public checks and the .NET tests. Commit only the scrubbed golden
   fixtures, not the raw bundle or private map.

For one-off identifier cleanup of an already scrubbed text file, use
`remap_identifiers.py --write --identifier-map <local-map> <explicit-path>`.
Without `--write`, the command is a check. Avoid running write mode on a
directory until its file selection and diff have been reviewed.

## Scope and limitations

The privacy scanner checks fixture JSON, text, and logs plus public Markdown
docs without requiring git or private captures. Documentation and special
protocol values are safe by default. The allowlist contains stable pseudonym
forms for existing golden fixtures and separate exceptions for deliberately
synthetic raw example inputs. Generated outputs do not inherit those raw-input
exceptions. Review every proposed new exception.

The scanner complements secret scanning and manual review. Neither scanner
proves that a locally administered MAC or documentation address is synthetic,
nor that prose is free of private information. The JSON pipeline also
pseudonymizes `fingerprint` and `x_ssh_hostkey_fingerprint` values.

The JSON pipeline does not reconstruct the two encrypted ESP32 `.bin`
fixtures. Those are retained as independent CBC and GCM codec fixtures with
their original protocol-version and encryption flags. Their decoded payloads
have been scrubbed, given deterministic pseudonyms for device and host-key
identifiers, and restricted to documentation IP addresses before being
re-encrypted. The pipeline does not capture from a controller, decrypt wire
traffic, or prove that a model is safe to provision. See
`docs/device-support.md` for the complete model onboarding and
hardware-validation procedure.
