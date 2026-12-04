# Product

<!-- impeccable:product-schema 1 -->

This record covers Stream Studio, the Windows app in this repository. It is not about the owner's website
and relay, which live in a separate project that has its own PRODUCT.md.

Facts marked *(inferred)* come from the repository or from the owner's earlier requests rather than from
a direct answer. Everything else was confirmed through the project coordinator, who speaks with the owner.

## Platform

web

## Users

One user: the owner. She is a Twitch streamer who also goes live on TikTok through Stream Studio. She is
not a developer. In her words, she wants the app "incredibly user friendly" and "just like StreamLabs".

She streams games from one Windows 11 PC, usually in the evening, and may change her
scenes and layout while she is live.

## Product Purpose

Run her whole stream from one app, with no OBS or Streamlabs open: scenes and sources, sound, alerts and
overlays, soundboards, stickers, goals and timers, and going live to Twitch and TikTok at the same time.

Success means:

- she never has to open OBS or Streamlabs. In her words: "I don't even need to open up obs studio at all,
  just like StreamLabs";
- she never has to read a technical term to get something done *(inferred)*;
- she can make a change mid-stream without worrying that viewers will see a mistake *(inferred)*.

## Positioning

OBS's own video engine (libobs) runs inside Stream Studio, so she gets OBS-quality capture and encoding
with a Streamlabs-style, plain-language interface, and one app sends to Twitch and a vertical TikTok
stream at once. It can copy her existing OBS and Streamlabs scenes and widgets. An advanced mode can
still drive her own OBS instead of the built-in engine.

## Operating Context

- **Hardware:** one Windows 11 gaming PC (a modern 8-core CPU, an NVIDIA RTX graphics card, 64 GB RAM).
  Game capture, a capture card, a webcam and a microphone.
- **Input:** mouse and keyboard, plus Stream Deck buttons that press hotkeys.
- **While live:** the app runs alongside a game. Editing happens in short moments between gameplay, so
  every action must be quick to find, quick to undo, and quiet.
- **Streams:** Twitch gets one quality, passed through unchanged: at most 1080p at 60 frames a second
  and 6000 kbps, the best Twitch takes without its Enhanced Broadcasting (which only works in apps
  Twitch supports). TikTok gets a vertical picture (1080x1920 at up to 60 frames a second, or 720x1280
  on the Light setting or while Twitch is below 1080p), never better than Twitch's.
- **Picture:** the canvas is 1920x1080. Her Streamlabs scenes were made at 2560x1440 and are scaled by
  0.75 when copied (for example, 8 scenes with 144 items).

## Capabilities and Constraints

- **App shell:** a Blazor UI with Fluent UI components, shown in WebView2 inside a WPF window.
- **Engine modes:** the built-in engine (libobs from OBS Studio 32.2.2), her own OBS 29.1.3 (websocket
  5.2.3), and OBS 32.x. Features must work in all three or say plainly what is different.
- **Wording:** in built-in mode nothing says "OBS". The app speaks of scenes, "What's in this scene",
  "Move and resize", "What viewers see" and "the TikTok area".
- **Performance:** measured on a modern gaming PC in 0.3.0, Stream Studio used about 4.3% CPU while she was live.
  In 0.7.0, the built-in engine sent 1080p at 60 frames a second to Twitch and TikTok's 1080x1920
  picture at 60 to test servers on a modern gaming PC with about 2% CPU and no lost frames.
- **Safety:** most changes can be undone straight after. Nothing she does in an editor should interrupt
  what viewers see without her asking.
- **Privacy:** stream keys, Streamlabs widget links and tokens are never shown, logged or put in
  screenshots. Keys leave her PC only over a checked secure connection where the platform offers one
  (Twitch, YouTube, Kick); TikTok doesn't, so it gets them the way other streaming apps send them.
  Nothing falls back to an unsecured connection by itself, and OBS's stream settings are never read
  from another PC.
- **Chat:** read-only, with no sign-ins and no replies. Twitch is the only chat read, anonymously, and
  only while something shows it. TikTok comments are not read until TikTok offers an official way; she
  chose this, so no unofficial TikTok connections. Each message shows its platform's logo. The combined
  chat lives in the app; on stream, each picture shows only its own platform's chat. Twitch's
  simulcasting rules say not to show merged chat from other platforms on Twitch, and TikTok's LIVE
  guidelines say not to show information from other platforms, so Twitch chat stays off TikTok's picture.

## Brand Commitments

- **Name:** Stream Studio.
- **Voice:** plain, friendly, second person ("you"). Controls name their action. Messages say what
  happened and what to do next. *(inferred from the existing copy and README)*

## Evidence on Hand

- No testimonials, customer quotes, benchmarks or press exist. Do not invent them.
- Screenshots and test fixtures use synthetic data only, never her real scenes, keys or widget links.
- `README.md` introduces the project; `MANUAL.md` is the user guide and must match what the app does.

## Product Principles

1. **Plain words over power words.** If a term needs explaining, use a different term.
   *(from "incredibly user friendly")*
2. **Familiar first.** Where Streamlabs or OBS habits exist (shortcuts, menus, handles), follow them
   unless they would confuse her. *(from "just like StreamLabs")*
3. **Calm while live.** Every change is easy to undo, nothing pops up uninvited, and the stream is never
   interrupted by editing.
4. **One app.** She should never need to open OBS or Streamlabs, and the built-in mode never sends her
   there.
5. **Light on the PC.** The stream's smoothness comes before extra features.

## Accessibility & Inclusion

Keyboard use and screen-reader labels are already built into the app (for example, status pills have
separate spoken text), and should stay that way. *(inferred from the code)* No other specific need has
been stated.
