# Security

## Reporting a problem

Use **Report a vulnerability** under this repository's Security tab. It opens a private report that only the maintainers
see. Please don't open a public issue for something that could put people at risk.

Say what you did, what happened, and which version (About, in the app).

Only the latest release is fixed.

## What Ferry does and doesn't protect

- **Updates** are downloaded from this repository's releases and checked against the release's `SHA256SUMS.txt` before
  they run. The builds aren't code-signed yet.
- **Logins** (a server's key passphrase, a plugin's API key) are kept encrypted for your Windows user, never in
  `settings.json`. The queue and the settings themselves are plain files.
- **The app lock** is a lock on the window, not encryption.
- **Server mode** talks to your server over SSH with OpenSSH, and remembers the server's key: a changed key stops it.
  Connections prefer AES-256 and use a quantum-safe key exchange where both ends have one (OpenSSH 8.9 or newer on the
  server). A server that has used one is held to it; with one that can't, Ferry still connects, and says so.
- **Files waiting on the server** are as they are unless Encrypt finished files is on. Then each is encrypted with
  AES-256-GCM once it has finished, under a key only the PC can work out (ECDH on P-256, which isn't quantum-safe); the
  server has just the public half. It hides what is in a file from someone who reads the disk or a backup later. It
  doesn't hide names, links or sizes, or the file while it downloads, and the unencrypted copy is deleted, not wiped.
  Someone who controls the server can read a file as it downloads, or replace the key.
- **The key that opens them** is encrypted for your Windows account (DPAPI). A key backup holds the same key, encrypted
  with AES-256-GCM under its password (PBKDF2-SHA512, 600,000 rounds). Whoever has the file can try passwords for as long
  as they like, so choose a long one. Changing it means saving a new backup, and the old file still opens with the old.
- **Links that aren't encrypted** (http, ftp) are tried over https first and otherwise downloaded with a warning, or
  refused if you choose so. Someone in the way can block https to force the warning, so refuse them if that matters.
  This is about the file itself: pages, lists and streams a plugin reads to find it may still use http.
- **Installed plugins are programs.** One runs on your server as the user Ferry signs in as and can do whatever that
  user can. There is no sandbox. A signature on a package says its files are as the holder of a key left them; it
  doesn't say who they are or that the plugin is safe. Install only what you trust, and consider a user on the server
  that is Ferry's alone.
