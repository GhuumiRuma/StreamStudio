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
| QRCoder (draws the cloud library setup code as a code a phone can scan) | 1.9.0 | MIT | Raffael Herrmann, Shane Krueger | https://github.com/Shane32/QRCoder |
| Microsoft.Web.WebView2 (SDK) | 1.0.3179.45 | BSD-style (below) | Microsoft Corporation | https://aka.ms/webview |
| Simple Icons: the Twitch logo shape (`platform-twitch.svg`, see Platform logos below) | 16.35.0 | CC0-1.0 (public domain) | Simple Icons contributors | https://github.com/simple-icons/simple-icons |
| Microsoft.ML.OnnxRuntime (runs the face models for Makeup and touch-up on the CPU, inside the video engine) | 1.32.0 | MIT | Microsoft Corporation | https://github.com/microsoft/onnxruntime |
| MediaPipe Face Landmarker, 478 points (`face_landmarker_Nx3x256x256.onnx`, see Face models below) | float16 weights from `face_landmarker.task` | Apache-2.0 (below) | The MediaPipe Authors (Google) | https://github.com/google-ai-edge/mediapipe, https://github.com/yakhyo/mediapipe-face-mesh-onnx |
| MediaPipe BlazeFace short-range face detector (`face_detection_short_range.onnx`, see Face models below) | float16 weights from MediaPipe 0.10.14 | Apache-2.0 (below) | The MediaPipe Authors (Google) | https://github.com/google-ai-edge/mediapipe, https://github.com/yakhyo/mediapipe-face-mesh-onnx |
| MediaPipe Selfie Multiclass segmenter (`selfie_multiclass_256x256.onnx`, see Face models below) | ONNX conversion of `selfie_multiclass_256x256.tflite` | Apache-2.0 (below) | The MediaPipe Authors (Google) | https://github.com/google-ai-edge/mediapipe, https://huggingface.co/senty-au/selfie_multiclass_256x256-ONNX |

### Embedded ReelForge editor

The owner's [ReelForge](https://github.com/GhuumiRuma/reelforge) is built at commit
`bf4333ae27c0bc75c84cbf17dd30eb733d36bda3` and included locally, with a Stream Studio file-import bridge.
ReelForge's licence and third-party notices are included at `reelforge\LICENSE` and
`reelforge\THIRD_PARTY_NOTICES.md`; its dependency lockfile and dependency licence texts are included in
`reelforge\licences`.
This includes React, Zustand, Immer, idb and Lucide (MIT), the editor's fonts under their packaged licences,
and [Mediabunny](https://github.com/Vanilagy/mediabunny) 1.61.0 and its AAC encoder (MPL-2.0).
The corresponding Mediabunny source from the locked npm packages is included beside those licence texts.
ReelForge itself is distributed under the ReelForge License, version 1.0, including its Commons Clause
condition. See the included copy for the complete terms.

### Face models and ONNX Runtime (Makeup and touch-up)

Makeup and touch-up uses three small models that run on your PC's processor, through Microsoft's
[ONNX Runtime](https://github.com/microsoft/onnxruntime) 1.32.0 (MIT). The models are inside the video engine
(`StreamStudio.Engine.exe`), so nothing is downloaded for them, and the engine checks each one against its SHA-256
fingerprint before it loads it:

- Face detector, MediaPipe BlazeFace short-range: `face_detection_short_range.onnx` (470,549 bytes, SHA-256
  `2f2689b040becf555706d2cb978d2f0e3296ea82413734fba9a856c66c5f2b17`).
- Face Landmarker, 478 points including the irises: `face_landmarker_Nx3x256x256.onnx` (4,864,717 bytes, SHA-256
  `111795f8703cdeb6d0c68a9f3cc966a0f23f8786bb00f4577a11f461fc4276ac`).
- Cover finder, MediaPipe Selfie Multiclass: `selfie_multiclass_256x256.onnx` (16,454,560 bytes, SHA-256
  `35ec1ecd9ee7f85073c99c00020b7f6751b69506eeacf683bc8665f6117f85b0`). It tells hands and objects from the face so
  makeup isn't drawn over them. Google's `selfie_multiclass_256x256.tflite` converted to ONNX, unchanged otherwise, as
  published at https://huggingface.co/senty-au/selfie_multiclass_256x256-ONNX (Apache-2.0).

The first two are Google's MediaPipe models (Apache License 2.0, text below), taken as ONNX files from the `weights` release of
https://github.com/yakhyo/mediapipe-face-mesh-onnx (also Apache-2.0). That project rebuilds each network and loads it
with Google's weights: the Face Landmarker's from Google's `face_landmarker.task`, BlazeFace's from the model bundled in
MediaPipe 0.10.14. Google stores those weights as float16; the project reads them as float32 and adds no quantisation.
Stream Studio doesn't change the files. Google's source is https://github.com/google-ai-edge/mediapipe.

Stream Studio makes no internet connection for any of this, and nothing about your face or your pictures is sent
anywhere. ONNX Runtime can write short usage notes (the name of each model it opens, timings and driver names, never
pictures, faces or positions) to Windows' own diagnostic events; Stream Studio asks it not to before it opens a model.
A few notes about the runtime itself are written while it starts up, before it can be asked, and can't be stopped; they
hold no pictures, faces or positions. Windows treats them like other diagnostic data, so whether any of it is shared
with Microsoft follows your Windows privacy settings (Settings > Privacy & security > Diagnostics & feedback).

ONNX Runtime's licence and the notices for the libraries built into it (`LICENSE` and `ThirdPartyNotices.txt`) are
installed with Stream Studio in the `licences\onnxruntime` folder, next to this file.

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

### Apache License 2.0 (applies to the face models)

```
                                 Apache License
                           Version 2.0, January 2004
                        http://www.apache.org/licenses/

   TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

   1. Definitions.

      "License" shall mean the terms and conditions for use, reproduction,
      and distribution as defined by Sections 1 through 9 of this document.

      "Licensor" shall mean the copyright owner or entity authorized by
      the copyright owner that is granting the License.

      "Legal Entity" shall mean the union of the acting entity and all
      other entities that control, are controlled by, or are under common
      control with that entity. For the purposes of this definition,
      "control" means (i) the power, direct or indirect, to cause the
      direction or management of such entity, whether by contract or
      otherwise, or (ii) ownership of fifty percent (50%) or more of the
      outstanding shares, or (iii) beneficial ownership of such entity.

      "You" (or "Your") shall mean an individual or Legal Entity
      exercising permissions granted by this License.

      "Source" form shall mean the preferred form for making modifications,
      including but not limited to software source code, documentation
      source, and configuration files.

      "Object" form shall mean any form resulting from mechanical
      transformation or translation of a Source form, including but
      not limited to compiled object code, generated documentation,
      and conversions to other media types.

      "Work" shall mean the work of authorship, whether in Source or
      Object form, made available under the License, as indicated by a
      copyright notice that is included in or attached to the work
      (an example is provided in the Appendix below).

      "Derivative Works" shall mean any work, whether in Source or Object
      form, that is based on (or derived from) the Work and for which the
      editorial revisions, annotations, elaborations, or other modifications
      represent, as a whole, an original work of authorship. For the purposes
      of this License, Derivative Works shall not include works that remain
      separable from, or merely link (or bind by name) to the interfaces of,
      the Work and Derivative Works thereof.

      "Contribution" shall mean any work of authorship, including
      the original version of the Work and any modifications or additions
      to that Work or Derivative Works thereof, that is intentionally
      submitted to Licensor for inclusion in the Work by the copyright owner
      or by an individual or Legal Entity authorized to submit on behalf of
      the copyright owner. For the purposes of this definition, "submitted"
      means any form of electronic, verbal, or written communication sent
      to the Licensor or its representatives, including but not limited to
      communication on electronic mailing lists, source code control systems,
      and issue tracking systems that are managed by, or on behalf of, the
      Licensor for the purpose of discussing and improving the Work, but
      excluding communication that is conspicuously marked or otherwise
      designated in writing by the copyright owner as "Not a Contribution."

      "Contributor" shall mean Licensor and any individual or Legal Entity
      on behalf of whom a Contribution has been received by Licensor and
      subsequently incorporated within the Work.

   2. Grant of Copyright License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      copyright license to reproduce, prepare Derivative Works of,
      publicly display, publicly perform, sublicense, and distribute the
      Work and such Derivative Works in Source or Object form.

   3. Grant of Patent License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      (except as stated in this section) patent license to make, have made,
      use, offer to sell, sell, import, and otherwise transfer the Work,
      where such license applies only to those patent claims licensable
      by such Contributor that are necessarily infringed by their
      Contribution(s) alone or by combination of their Contribution(s)
      with the Work to which such Contribution(s) was submitted. If You
      institute patent litigation against any entity (including a
      cross-claim or counterclaim in a lawsuit) alleging that the Work
      or a Contribution incorporated within the Work constitutes direct
      or contributory patent infringement, then any patent licenses
      granted to You under this License for that Work shall terminate
      as of the date such litigation is filed.

   4. Redistribution. You may reproduce and distribute copies of the
      Work or Derivative Works thereof in any medium, with or without
      modifications, and in Source or Object form, provided that You
      meet the following conditions:

      (a) You must give any other recipients of the Work or
          Derivative Works a copy of this License; and

      (b) You must cause any modified files to carry prominent notices
          stating that You changed the files; and

      (c) You must retain, in the Source form of any Derivative Works
          that You distribute, all copyright, patent, trademark, and
          attribution notices from the Source form of the Work,
          excluding those notices that do not pertain to any part of
          the Derivative Works; and

      (d) If the Work includes a "NOTICE" text file as part of its
          distribution, then any Derivative Works that You distribute must
          include a readable copy of the attribution notices contained
          within such NOTICE file, excluding those notices that do not
          pertain to any part of the Derivative Works, in at least one
          of the following places: within a NOTICE text file distributed
          as part of the Derivative Works; within the Source form or
          documentation, if provided along with the Derivative Works; or,
          within a display generated by the Derivative Works, if and
          wherever such third-party notices normally appear. The contents
          of the NOTICE file are for informational purposes only and
          do not modify the License. You may add Your own attribution
          notices within Derivative Works that You distribute, alongside
          or as an addendum to the NOTICE text from the Work, provided
          that such additional attribution notices cannot be construed
          as modifying the License.

      You may add Your own copyright statement to Your modifications and
      may provide additional or different license terms and conditions
      for use, reproduction, or distribution of Your modifications, or
      for any such Derivative Works as a whole, provided Your use,
      reproduction, and distribution of the Work otherwise complies with
      the conditions stated in this License.

   5. Submission of Contributions. Unless You explicitly state otherwise,
      any Contribution intentionally submitted for inclusion in the Work
      by You to the Licensor shall be under the terms and conditions of
      this License, without any additional terms or conditions.
      Notwithstanding the above, nothing herein shall supersede or modify
      the terms of any separate license agreement you may have executed
      with Licensor regarding such Contributions.

   6. Trademarks. This License does not grant permission to use the trade
      names, trademarks, service marks, or product names of the Licensor,
      except as required for reasonable and customary use in describing the
      origin of the Work and reproducing the content of the NOTICE file.

   7. Disclaimer of Warranty. Unless required by applicable law or
      agreed to in writing, Licensor provides the Work (and each
      Contributor provides its Contributions) on an "AS IS" BASIS,
      WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
      implied, including, without limitation, any warranties or conditions
      of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A
      PARTICULAR PURPOSE. You are solely responsible for determining the
      appropriateness of using or redistributing the Work and assume any
      risks associated with Your exercise of permissions under this License.

   8. Limitation of Liability. In no event and under no legal theory,
      whether in tort (including negligence), contract, or otherwise,
      unless required by applicable law (such as deliberate and grossly
      negligent acts) or agreed to in writing, shall any Contributor be
      liable to You for damages, including any direct, indirect, special,
      incidental, or consequential damages of any character arising as a
      result of this License or out of the use or inability to use the
      Work (including but not limited to damages for loss of goodwill,
      work stoppage, computer failure or malfunction, or any and all
      other commercial damages or losses), even if such Contributor
      has been advised of the possibility of such damages.

   9. Accepting Warranty or Additional Liability. While redistributing
      the Work or Derivative Works thereof, You may choose to offer,
      and charge a fee for, acceptance of support, warranty, indemnity,
      or other liability obligations and/or rights consistent with this
      License. However, in accepting such obligations, You may act only
      on Your own behalf and on Your sole responsibility, not on behalf
      of any other Contributor, and only if You agree to indemnify,
      defend, and hold each Contributor harmless for any liability
      incurred by, or claims asserted against, such Contributor by reason
      of your accepting any such warranty or additional liability.

   END OF TERMS AND CONDITIONS

   APPENDIX: How to apply the Apache License to your work.

      To apply the Apache License to your work, attach the following
      boilerplate notice, with the fields enclosed by brackets "[]"
      replaced with your own identifying information. (Don't include
      the brackets!)  The text should be enclosed in the appropriate
      comment syntax for the file format. We also recommend that a
      file or class name and description of purpose be included on the
      same "printed page" as the copyright notice for easier
      identification within third-party archives.

   Copyright [yyyy] [name of copyright owner]

   Licensed under the Apache License, Version 2.0 (the "License");
   you may not use this file except in compliance with the License.
   You may obtain a copy of the License at

       http://www.apache.org/licenses/LICENSE-2.0

   Unless required by applicable law or agreed to in writing, software
   distributed under the License is distributed on an "AS IS" BASIS,
   WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
   See the License for the specific language governing permissions and
   limitations under the License.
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
- Twitch, TikTok, YouTube, Kick, OBS, Streamlabs, MediaPipe and ONNX Runtime are trademarks of their respective owners.
  Stream Studio isn't affiliated with or endorsed by any of them.

## Development-only (not distributed)

xUnit.net v3 (Apache-2.0), Microsoft.Playwright (MIT), Microsoft.AspNetCore.TestHost (MIT) and
Microsoft.Extensions.TimeProvider.Testing (MIT) are used only by the test projects.
