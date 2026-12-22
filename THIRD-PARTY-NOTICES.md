# Third-party notices

Pickles Playlist Editor ships these components. Full license texts are in the `licenses` folder next to the app.

## SoundTouch.Net 2.3.2
- License: LGPL-2.1-or-later (`licenses/LGPL-2.1.txt`)
- Source: https://github.com/owoudenberg/soundtouch.net, a C# port of SoundTouch by Olli Parviainen
- Used unmodified, as the separate `SoundTouch.Net.dll`. You may replace that file with your own build of the same library.

## NAudio 2.2.1
- License: MIT (`licenses/NAudio-MIT.txt`)
- Source: https://github.com/naudio/NAudio

## NAudio.Vorbis 1.5.0
- License: MIT (`licenses/NAudio.Vorbis-MIT.txt`)
- Source: https://github.com/naudio/Vorbis

## NVorbis 0.10.4
- License: MIT (`licenses/NVorbis-MIT.txt`)
- Source: https://github.com/NVorbis/NVorbis

## FFmpeg (bundled `ffmpeg.exe`)
- Build: `2025-11-02-git-f5eb11a71d-essentials_build-www.gyan.dev`, from https://www.gyan.dev/ffmpeg/builds/
- License: GPL v3 (`licenses/FFmpeg-GPL-3.0.txt`)
- Source: https://github.com/FFmpeg/FFmpeg/commit/f5eb11a71d . `ffmpeg.exe -buildconf` prints the build configuration.
- Used unmodified, as a separate program the editor runs. You may replace it with your own build.

## FFmpeg full build (downloaded only when you turn on the AI score)
- Build: `9.0.2-full_build-www.gyan.dev`, from https://github.com/GyanD/codexffmpeg/releases/tag/9.0.2
- License: GPL v3 (`licenses/FFmpeg-GPL-3.0.txt`)
- Source: https://github.com/FFmpeg/FFmpeg/commit/946fcce07b
- Downloaded unmodified from this app's `aiscan-v1` release into `%LOCALAPPDATA%\PicklesPlaylistEditor\aiscan\aiscan-v1\`.

## Chromaprint fpcalc 1.6.2 (bundled `fpcalc.exe`)
- Build: `chromaprint-fpcalc-1.6.2-windows-x86_64.zip` from https://github.com/acoustid/chromaprint/releases/tag/v1.6.2 (zip sha256 `b74369726676670af3ab0eadff45f960cf969fdf4a87a971ba37eaf8d530e874`)
- License: LGPL 2.1 as a whole (`licenses/LGPL-2.1.txt`); Chromaprint's own code is MIT (`licenses/Chromaprint-LICENSE.txt`). It statically includes FFmpeg libraries (libavcodec 62.11, libavformat 62.3, libswresample 6.1) under the LGPL 2.1.
- Source: https://github.com/acoustid/chromaprint/tree/v1.6.2 . `fpcalc.exe -version` prints the FFmpeg versions. The FFmpeg 8.0 libraries come from https://github.com/acoustid/ffmpeg-build/releases/tag/v8.0-1 (FFmpeg source: https://github.com/FFmpeg/FFmpeg/tree/n8.0).
- Used unmodified, as a separate program the editor runs to fingerprint songs for Look up artists. You may replace it with your own build.

## ONNX Runtime 1.28.3 (Windows ML build)
- Ships as part of the Windows App SDK, in the package Microsoft.Windows.AI.MachineLearning 2.5.103, as `onnxruntime.dll` and `Microsoft.ML.OnnxRuntime.dll`. Used to run the AI-likelihood model on the CPU.
- License: the Microsoft Windows ML Runtime license terms (`licenses/WindowsML-License.txt`). Its third-party notices are in `licenses/WindowsML-ThirdPartyNotices.txt`.
- Upstream ONNX Runtime is MIT-licensed open source: https://github.com/microsoft/onnxruntime
- This build can emit Windows diagnostic (TraceLogging) events. One start-up event (runtime version and process details) fires when ONNX Runtime starts, before an app can turn them off; the app then switches them off before it loads the model, so no session events follow. No audio, file names or song information is part of them.

## SONICS model (downloaded only when you turn on the AI score)
- SpecTTTra-β 120 s from SONICS (Synthetic Or Not - Identifying Counterfeit Songs), by Md Awsafur Rahman et al.: https://github.com/awsaf49/sonics
- Weights: Hugging Face `awsaf49/sonics-spectttra-beta-120s`, revision `cc49422a98b5b92700876c608d0f9cdf27214a3e`, exported to ONNX.
- License: MIT for the code and weights (`licenses/SONICS-MIT.txt`, which also states the dataset terms). The training dataset is CC BY-NC 4.0 (non-commercial); Pickles Playlist Editor is free and non-commercial.
- Downloaded into `%LOCALAPPDATA%\PicklesPlaylistEditor\aiscan\aiscan-v1\`.

## HTDemucs model (downloaded only when Blend separates stems)
- Hybrid Transformer Demucs (Demucs v4, `htdemucs`), by Simon Rouard, Francisco Massa and Alexandre Défossez (Meta): https://github.com/facebookresearch/demucs
- Weights: `955717e8-8726e21a.th` (sha256 `8726e21a993978c7ba086d3872e7608d7d5bfca646ca4aca459ffda844faa8b4`) from demucs 4.1.0, exported to ONNX by `devtools/aiscan/export_htdemucs.py` with the STFT outside the model.
- License: MIT for the code and weights (`licenses/Demucs-MIT.txt`).
- Downloaded into `%LOCALAPPDATA%\PicklesPlaylistEditor\stems\`. It separates only the stretches of songs that a blend's transitions need, on this computer.
