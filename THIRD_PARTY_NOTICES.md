# Third-party components

| Component | Version | License (verify against the files in this folder) |
|---|---|---|
| whisper.cpp | v1.9.6 | MIT |
| llama.cpp | v1.1.0 | MIT |
| OpenAI Whisper models (large-v3-turbo q5_0, small q5_1) | see model-report.md | MIT |
| Silero VAD model | v5.1.2 | MIT |
| Tencent Hy-MT3 1.8B Q4_K_M | see model-report.md | Apache-2.0 (build stops if this cannot be confirmed) |
| NAudio | 2.2.1 | MIT |
| .NET runtime and Windows Forms | 10.0 | MIT |

Engines are statically linked with bundled libraries (for example cpp-httplib and nlohmann/json).
A full review of those notices is still needed before any commercial release.
