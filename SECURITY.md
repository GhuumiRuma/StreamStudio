# Security

Thanks for helping keep Stream Studio, and the people who use it, safe.

## Found a security problem? Tell us privately

1. Open this repository's **Security** tab.
2. Click **Report a vulnerability**.
3. Tell us what you found and how to see it. Short and simple is fine.

**Please don't open a public issue** (or post anywhere public) about a security problem. Anyone could read it before it's fixed. Please keep the details to yourself until we've had a chance to fix it.

> **Never paste real secrets** into a report, an issue, a screenshot or a log: no Twitch tokens, no stream keys, no overlay link with `token=` in it, and never your `secrets.dat` file. Swap them for `XXXX` first. If a real secret gets shared by accident, treat it as leaked (see [If a secret leaks](#if-a-secret-leaks)).

Stream Studio is a small project, so we can't promise how quickly we'll reply.

## Supported versions

Only the **latest release** gets security fixes. If you use an older version, please update and check that the problem is still there before you report it.

## What's worth reporting

Stream Studio runs on your own PC. These are the parts that matter most:

- **Keys and sign-in.** Stream keys, the OBS password, your Twitch sign-in and other private values are kept in `secrets.dat` (in `%APPDATA%\StreamStudio`), encrypted with Windows DPAPI so only your Windows account can read it. They are masked in logs, error messages and **Copy diagnostics** reports, and your Twitch sign-in only goes to Twitch. A way to get at them, or to make them show up somewhere they shouldn't (a log, an error message, the overlay), is worth reporting.
- **The overlay server.** It only listens on `127.0.0.1` (this PC only, port 17645 by default), and its pages need a secret token in the address. A way around that is worth reporting.
- **OBS on another PC.** This is off by default. If you turn on **Allow OBS on another PC**, the port that receives your picture (1935 by default) also listens on your home network, and a private publish key is required. A way in without the key is worth reporting.
- **Going live.** Stream Studio checks it's really talking to Twitch, YouTube or Kick before it sends your key, and it never switches to an insecure connection by itself. (TikTok doesn't offer a secure connection for apps.)
- **Downloads.** The streaming tools and the video engine are downloaded on first run and checked against pinned SHA-256 hashes before they're used.

## What Stream Studio does not do

- There is **no Client Secret anywhere**: not in the code, and nothing in the app asks for one.
- Twitch sign-in uses Twitch's **Device Code** flow with a **Public** client. You approve it on Twitch's own website, so Stream Studio never sees your Twitch password. It needs no web server and no open port for sign-in.
- The **Twitch Client ID is public by design.** It only says which app is asking, like a name tag, and it isn't a password. Seeing it in the code or in `settings.json` isn't a vulnerability.

## Not a vulnerability

- Anything that needs someone to already control your PC or run as your Windows account, such as malware. That's how DPAPI works: a program running as you can ask Windows to unlock your keys.
- Someone using a stream key, overlay link or publish key that you showed or shared with them.
- Using **Allow OBS on another PC** on a network you don't trust. Your picture and the key cross your network without a secure connection, and the [README](README.md) says so.
- The installer isn't code-signed yet, so Windows shows "Windows protected your PC". That's known.
- Bugs in software Stream Studio uses (Windows, Twitch, MediaMTX, FFmpeg, OBS's video engine). Please tell those projects. If Stream Studio uses them in an unsafe way, tell us.

## If a secret leaks

- **Stream key:** make a new one on the platform's website and paste it into **Go Live**. The old key stops working straight away.
- **Twitch sign-in:** click **Disconnect Twitch**. It deletes your sign-in from your PC and takes it back on Twitch. You can also remove Stream Studio under **Connections** in your Twitch settings.
- **Overlay link:** if you use your own OBS, click **Reset overlay link** on the OBS setup page, then set up OBS again.

More about how keys are kept safe is in the [README](README.md): see "How Stream Studio keeps your keys safe" and "Your data and privacy".
