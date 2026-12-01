---
title: "Operator device posture report format (v1)"
type: standard
area: identity
owner: Identity (IdentityService/admin-app)
status: approved
classification: internal
last_reviewed: 2026-11-29
review_cycle: 12m
---

# Operator device posture report format (v1)

Zero Trust 2.3. This is the contract a device posture agent on an operator workstation
must follow to report posture to IdentityService. IdentityService verifies every report
against the public key enrolled for the device; a report that fails any check changes
nothing.

## 1. Key pair and enrolment

- Algorithm: **ECDSA on curve P-256 (secp256r1 / prime256v1) with SHA-256**. No other
  curve or algorithm is accepted. (Ed25519 was not chosen because .NET 8 has no built-in
  Ed25519 verifier.)
- The agent generates the key pair once and keeps the private key on the device
  (TPM / Secure Enclave / OS key store where available; never exported).
- The owner enrols the device while signed in with a fresh MFA step-up:

  ```
  POST /api/v1/device-posture/devices
  { "name": "hung-macbook", "platform": "macos", "publicKey": "<key>" }
  ```

  `publicKey` is either a PEM block (`-----BEGIN PUBLIC KEY-----`, SubjectPublicKeyInfo)
  or the base64 (standard alphabet) of the DER SubjectPublicKeyInfo. `platform` is
  `windows`, `macos` or `linux`. The response contains the device `id` (a GUID) the agent
  must put in every report, and the key `fingerprint`:
  `SHA256:` + unpadded standard base64 of SHA-256 over the DER SubjectPublicKeyInfo.

  Generate a key with OpenSSL, for example:

  ```
  openssl ecparam -name prime256v1 -genkey -noout -out device.key
  openssl ec -in device.key -pubout -out device.pub      # paste device.pub
  ```

## 2. Request

```
POST /api/v1/device-posture/reports
Content-Type: application/json
X-Device-Signature: <base64url signature>
```

The endpoint is anonymous at the HTTP layer (no bearer token, no cookie); the signature is
the authentication. It is rate limited per client address (the `webhook` policy,
120 requests per minute by default).

Body (all fields required):

| Field            | Type    | Format                                                                 |
|------------------|---------|------------------------------------------------------------------------|
| `deviceId`       | string  | Device GUID from enrolment, `xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx`       |
| `timestamp`      | string  | UTC, exactly `yyyy-MM-ddTHH:mm:ssZ` (e.g. `2026-11-29T08:15:00Z`)        |
| `nonce`          | string  | 16-128 characters from `A-Z a-z 0-9 - _`; use 16+ random bytes, base64url |
| `osVersion`      | string  | 1-64 characters from letters, digits, space and `. _ + ( ) / -`          |
| `lastPatchDate`  | string  | `yyyy-MM-dd`, date the last OS security update was installed            |
| `diskEncryption` | boolean | full-disk encryption on (BitLocker / FileVault / LUKS)                  |
| `screenLock`     | boolean | screen lock with password on idle is enabled                           |
| `firewall`       | boolean | host firewall enabled                                                  |

## 3. Canonical string and signature

The signature is computed over the UTF-8 bytes of this string: nine lines joined with a
single line feed (`\n`, 0x0A), **no trailing newline**, no other whitespace:

```
hishope-device-posture-v1
<deviceId>          lower-case GUID with hyphens ("D" format)
<timestamp>         exactly as sent in the body
<nonce>             exactly as sent
<osVersion>         exactly as sent
<lastPatchDate>     exactly as sent
<diskEncryption>    "true" or "false"
<screenLock>        "true" or "false"
<firewall>          "true" or "false"
```

Example (device `3f2b...`, values shown on separate lines):

```
hishope-device-posture-v1
3f2b9c4e-1a2b-4c3d-8e9f-0a1b2c3d4e5f
2026-11-29T08:15:00Z
q2V8xk0Rr3m9b1Yt7sPzLw
14.6.1
2026-11-20
true
true
true
```

Signature: ECDSA P-256 / SHA-256 over those bytes, encoded as **base64url without
padding** of the 64-byte IEEE P1363 form (`r || s`, 32 bytes each). The DER
(`SEQUENCE { r, s }`) form is also accepted. Put it in the `X-Device-Signature` header.

OpenSSL produces DER: `printf '%s' "$CANONICAL" | openssl dgst -sha256 -sign device.key | basenc --base64url | tr -d '=\n'`.

## 4. Server checks (in this order)

1. Shape of the body: a malformed field answers `400` with field errors.
2. The device exists and is enabled.
3. `timestamp` is within **±5 minutes** of the server clock.
4. The signature verifies against the enrolled key.
5. The nonce was not seen for this device in the last 10 minutes (kept in Redis, set only
   after the signature verified).

Failures of checks 2-5 all answer the same `401` problem with
`errorCode = device_report_rejected`; the reason is only in the server log. A rejected
report does not change the stored posture.

## 5. Response and evaluation

`200`:

```json
{ "deviceId": "...", "status": "pass", "reasons": [], "freshPass": true, "receivedAt": "..." }
```

`status` is `pass`, `warn` or `fail`; `reasons` are machine-readable:

| Reason                     | Effect | When                                                                     |
|----------------------------|--------|--------------------------------------------------------------------------|
| `os_version_below_minimum` | fail   | below `Security:DevicePosture:MinimumOsVersion:<platform>` (if configured) |
| `os_version_unparseable`   | warn   | no dotted version number found while a minimum is configured            |
| `patch_age_exceeded`       | fail   | `lastPatchDate` older than `MaxPatchAgeDays` (default 30)                |
| `patch_date_in_future`     | warn   | `lastPatchDate` more than one day ahead of the server date               |
| `disk_encryption_off`      | fail   | `RequireDiskEncryption` (default true) and `diskEncryption` false        |
| `screen_lock_off`          | fail   | `RequireScreenLock` (default true) and `screenLock` false                |
| `firewall_off`             | fail   | `RequireFirewall` (default true) and `firewall` false                    |

A device counts as passing only while its latest report is `pass` and arrived within
`MaxReportAgeMinutes` (default 1440). Agents should report at least every hour and on
every change of a signal. The latest report is kept on the device; the newest
`HistoryLimit` (default 100) reports are kept as history.

## 6. Settings (`Security:DevicePosture`)

| Key                             | Default | Meaning                                                    |
|---------------------------------|---------|------------------------------------------------------------|
| `Mode`                          | `Warn`  | `Off`, `Warn` (log and count only) or `Enforce`            |
| `MinimumOsVersion:windows`      | none    | e.g. `10.0.22631`; platforms without an entry are not checked |
| `MinimumOsVersion:macos`        | none    | e.g. `14.6`                                                |
| `MinimumOsVersion:linux`        | none    | kernel or distribution version as reported                 |
| `MaxPatchAgeDays`               | `30`    |                                                            |
| `RequireDiskEncryption`         | `true`  |                                                            |
| `RequireScreenLock`             | `true`  |                                                            |
| `RequireFirewall`               | `true`  |                                                            |
| `MaxReportAgeMinutes`           | `1440`  | a passing report older than this is not fresh              |
| `HistoryLimit`                  | `100`   | reports kept per device                                    |

In `Enforce` mode: sign-in adds `device_posture_fresh=true` only when the user has an
enabled device with a fresh pass, and a privileged user without one gets no OpenShip
console groups (the console-access lookup returns no groups and `deniedReason`). An
approved, unexpired break-glass request for the permission `zerotrust.device.exempt`
exempts its subject from the console rule until the request expires (it does not add
`device_posture_fresh`, because that claim would outlive the exemption).
