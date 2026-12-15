# Security policy

Please report vulnerabilities through [GitHub private vulnerability reporting](https://github.com/MarioAlbertoDarrigo/LezioniPrivate/security/advisories/new) on [`MarioAlbertoDarrigo/LezioniPrivate`](https://github.com/MarioAlbertoDarrigo/LezioniPrivate).
Include the affected version, operating system, connection mode (USB or paired Wi-Fi), reproduction steps and impact.
Do not include access tokens, pairing keys, calendar URLs or personal data.

For the full security specification, offline-first network guard (`NetworkGuard`), manual pairing authentication (`PBKDF2-HMAC-SHA256` + SAS confirmation), and audit log rules, see [`docs/SICUREZZA.md`](docs/SICUREZZA.md). Note that the security rejection log (`~/Library/Application Support/PhoneBox/logs/security-rejections.jsonl`, with cross-platform fallbacks on Linux and Windows) is introduced by the macOS quick actions and server-side confirmations module (PR #3).

Security fixes target the latest version in [`MarioAlbertoDarrigo/LezioniPrivate`](https://github.com/MarioAlbertoDarrigo/LezioniPrivate). Install the latest agent and Android app together when a fix changes both sides.

PhoneBox can run shortcuts and control local applications. Keep the agent on loopback, its key-checked USB tunnel or its
authenticated, pinned-TLS Wi-Fi connection. User-defined commands (shortcuts, Control Deck tasks, and command widgets configured locally on the computer and launched exclusively through `IUserCommandGate` / `UserCommandGate` -> `UserCommandProcess`) are an explicit choice of the computer's user, never execute on `GET` or on a single unconfirmed request (`HTTP 428 confirmation_required` without a server-issued single-use confirmation lease, integrated with PR #3's challenge and JSONL audit log), and are not restricted by the optional Internet switch or content filtering (`curl`, `ssh`, and URLs are permitted in user-defined commands), whereas all built-in integrations and media streams are strictly governed by `NetworkGuard` and `ToolProcess`. Custom HTML widgets are sandboxed; they must use the documented widget messaging interface.

`GET /api/settings` leaves out keys and tokens except for the settings page in a browser, so that scripts and add-ons do
not read them by accident. It does not protect against a program running on this computer, which can send the page's
headers or save settings of its own.

Do not put a proxy in front of the local port (`127.0.0.1:8765`) to reach it from another device. It has no password
because only programs on this computer can reach it. A proxy that serves it on the network gives every device there the
settings page, so anyone on that network can add a command widget that runs any command. It weakens the checks that keep web
pages away, too: a rewritten `Host` lets DNS rebinding through, and the `Sec-Fetch-Site` check no longer helps for
browsers that do not send it or for a proxy that drops it, as a hand-written WebSocket relay often does. To use
PhoneBox from another device, pair it over Wi-Fi instead, or turn on the browser panel and pair the
browser with a code.
