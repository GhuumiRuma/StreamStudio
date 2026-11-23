# Third-party notices

Stream Studio itself is free software under the GNU General Public License, version 3 or later: see the `LICENSE`
file. It uses the open-source software listed below. Thank you to everyone who builds it.

## Downloaded on first run (not included in the installer)

Stream Studio downloads these programs from their official release pages the first time you set it up (the
OBS video engine only if you use it). Each download is checked against a pinned SHA-256 fingerprint before it's
unpacked into `%LOCALAPPDATA%\StreamStudioData\tools`, where it stays when Stream Studio updates. Stream Studio
runs MediaMTX and FFmpeg as separate programs; it doesn't link to them. Its video engine (`StreamStudio.Engine.exe`)
loads OBS's libobs.

### MediaMTX 1.21.1 (MIT)

- Copyright (c) 2019 aler9
- Home page: https://github.com/bluenviron/mediamtx
- Source for this version: https://github.com/bluenviron/mediamtx/tree/v1.21.1
- Download: https://github.com/bluenviron/mediamtx/releases/download/v1.21.1/mediamtx_v1.21.1_windows_amd64.zip
  (SHA-256 `faa97974861eb75a68b5aa326c78e7e7a6f670b5ef191bace78e715130381f23`)
- The licence text is saved next to the program (`tools\mediamtx\1.21.1\LICENSE`) and shown in Stream Studio's About page.

### FFmpeg 9.0.2 "essentials" build by Gyan Doshi (GPL-3.0-or-later)

- FFmpeg is licensed under the GNU LGPL/GPL; this build includes GPL components (for example libx264), so it's
  distributed under the GNU General Public License version 3.
- Build home page: https://www.gyan.dev/ffmpeg/builds/
- FFmpeg source for this build: https://github.com/FFmpeg/FFmpeg/commit/946fcce07b (release list:
  https://ffmpeg.org/download.html#releases). The build's `README.txt`, saved next to the program, lists the
  external libraries it contains and their versions.
- Download: https://github.com/GyanD/codexffmpeg/releases/download/9.0.2/ffmpeg-9.0.2-essentials_build.zip
  (SHA-256 `60f467265b1e312373dbcd92200c2618a74850f98d3d078e94296bb3fa2047ba`)
- The GPLv3 text is saved next to the program (`tools\ffmpeg\9.0.2\LICENSE`) and shown in Stream Studio's About page.
- You can use your own FFmpeg build instead (Settings > Tools).
- FFmpeg is a trademark of Fabrice Bellard, originator of the FFmpeg project.

### OBS Studio 32.2.2: libobs and its modules (GPL-2.0-or-later)

- Copyright (c) the OBS Project and its contributors.
- Home page: https://obsproject.com
- Source for this version: https://github.com/obsproject/obs-studio/tree/32.2.2
- Download: https://github.com/obsproject/obs-studio/releases/download/32.2.2/OBS-Studio-32.2.2-Windows-x64.zip
  (SHA-256 `4d6e40e3ab155f56b30de517380566a206d74b63cdf5ad49aa596924768f97e1`)
- Only the parts the video engine needs are unpacked into `tools\obs\32.2.2`: libobs, its Direct3D 11 renderer, the
  modules Stream Studio uses and the browser source's Chromium Embedded Framework. OBS's own program, its UI
  plugins, obs-websocket, scripting and the virtual camera are left out.
- Game capture uses OBS's own helper files from the same download, unchanged: `graphics-hook32.dll`,
  `graphics-hook64.dll`, `get-graphics-offsets32.exe`, `get-graphics-offsets64.exe`, `inject-helper32.exe`,
  `inject-helper64.exe`, `obs-vulkan32.json` and `obs-vulkan64.json`. The programs and DLLs are code-signed by the
  OBS Project, and each file's size and SHA-256 fingerprint are pinned. Like OBS Studio, the engine may copy a newer
  graphics hook into `C:\ProgramData\obs-studio-hook`, which OBS Studio and Streamlabs share.
- Those parts include libraries OBS is built with, each under its own open-source licence: FFmpeg, x264, Qt, curl,
  SRT, RIST, zlib, pthreads-win32 and the Chromium Embedded Framework (Chromium). OBS builds most of them from
  https://github.com/obsproject/obs-deps.
- The GPLv2 text is saved next to the engine (`tools\obs\32.2.2\LICENSE`) and shown in Stream Studio's About page.
- Because the video engine runs libobs, Stream Studio is released under the GNU General Public License,
  version 3 or later (the `LICENSE` file next to this one), which works with libobs's GPL-2.0-or-later and with the
  GPLv3 FFmpeg build above.

## Included in Stream Studio

| Component | Version | Licence | Copyright | Source |
| --- | --- | --- | --- | --- |
| .NET runtime and ASP.NET Core (bundled, self-contained) | 10.0 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/runtime, https://github.com/dotnet/aspnetcore |
| Microsoft.AspNetCore.Components.WebView | 10.0.9 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/aspnetcore |
| Microsoft.AspNetCore.Components.WebView.Wpf (Blazor Hybrid for WPF) | 10.0.110 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/maui |
| System.Security.Cryptography.ProtectedData | 10.0.9 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/runtime |
| System.Speech (local Windows speech recognition) | 10.0.9 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/runtime |
| Fluent UI Blazor components and icons | 4.14.4 | MIT | Microsoft Corporation | https://github.com/microsoft/fluentui-blazor |
| Velopack (installer and updates) | 1.2.158 | MIT | Velopack Ltd. | https://github.com/velopack/velopack |
| NAudio.Wasapi and NAudio.Core (the sound recorder listens to the microphone and speakers with them) | 3.3.0 | MIT | Mark Heath | https://github.com/naudio/NAudio |
| Microsoft.Web.WebView2 (SDK) | 1.0.3179.45 | BSD-style (below) | Microsoft Corporation | https://aka.ms/webview |
| Simple Icons: the Twitch logo shape (`platform-twitch.svg`, see Platform logos below) | 16.35.0 | CC0-1.0 (public domain) | Simple Icons contributors | https://github.com/simple-icons/simple-icons |

### Embedded ReelForge editor

The owner's [ReelForge](https://github.com/GhuumiRuma/reelforge) is built at commit
`ea21949a77bb3ecef5606b51d4fbea5e59953d21` and included locally, with a Stream Studio file-import bridge.
Its dependency lockfile and dependency licence texts are included in `reelforge\licences`.
This includes React, Zustand, Immer, idb and Lucide (MIT), the editor's fonts under their packaged licences,
and [Mediabunny](https://github.com/Vanilagy/mediabunny) 1.61.0 and its AAC encoder (MPL-2.0).
The corresponding Mediabunny source from the locked npm packages is included beside those licence texts.
ReelForge's own repository does not currently declare a distribution licence; this integration is for its
owner's use, not a grant to redistribute the owner's editor.

### MIT License (applies to the MIT components above)

```
Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
documentation files (the "Software"), to deal in the Software without restriction, including without limitation the
rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit
persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the
Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

### Microsoft.Web.WebView2 licence

```
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

### Platform logos in chat

Every chat message in Stream Studio (the chat panel in Studio, the Chat overlay page and the on-stream chat box) shows where it came
from. The platform's name is always the image's accessible label.

- **Twitch**: the Twitch "Glitch" shape from Simple Icons 16.35.0 (CC0-1.0), downloaded from
  https://cdn.jsdelivr.net/npm/simple-icons@16.35.0/icons/twitch.svg (SHA-256
  `dbe27bc02a01b8d89b6259cacef328c9fa70bb13c29f38c36eb1421863f6f0b6`). The only change is its colour, Twitch purple
  `#9146FF` (a `fill` on the outer element); the shape is unchanged. It's shown small, next to each message, only to say
  the message came from Twitch, as Twitch's trademark guidelines allow (https://legal.twitch.com/legal/trademark/):
  unaltered, not as part of Stream Studio's own name or logo, and without suggesting Twitch endorses Stream Studio.
- **TikTok, YouTube and Kick** show their name as a small word badge instead of a logo. TikTok's brand rules need
  written permission to use its logo; YouTube's need its icon at least 100 pixels wide and linking to YouTube; Kick
  hasn't published rules. Stream Studio doesn't read chat from these platforms yet, so these badges don't show today.

To add a logo for another platform, check its brand rules first, add the file next to `platform-twitch.svg` (named
`platform-<name>.svg`), set it in `ChatPlatforms.All` and record its source and licence here.

## Installed separately

- **Microsoft Edge WebView2 Runtime**: Microsoft Software License Terms. It's part of Windows 11; Stream Studio's
  installer adds it on Windows 10 PCs that don't have it yet.

## Services and trademarks

- Read-only chat (the chat panel in Studio, the Chat overlay page and the on-stream chat box) connects anonymously to Twitch chat
  (`irc-ws.chat.twitch.tv`) only while something shows chat, and shows emote images from `static-cdn.jtvnw.net`. It
  never signs in, never sends messages and doesn't connect to TikTok, YouTube or Kick.
- OBS Studio's program isn't included. With the built-in video engine, Stream Studio uses only OBS's libobs (above).
  With **My own OBS (advanced)**, it talks to your OBS through obs-websocket, which is built into OBS 28 and newer.
- **Copy from Streamlabs** only reads Streamlabs Desktop's scene collection files on this PC. Streamlabs widgets are
  web pages served by Streamlabs, shown the same way Streamlabs Desktop shows them.
- Twitch, TikTok, YouTube, Kick, OBS and Streamlabs are trademarks of their respective owners. Stream Studio isn't
  affiliated with or endorsed by any of them.

## Development-only (not distributed)

xUnit.net v3 (Apache-2.0), Microsoft.Playwright (MIT), Microsoft.AspNetCore.TestHost (MIT) and
Microsoft.Extensions.TimeProvider.Testing (MIT) are used only by the test projects.
