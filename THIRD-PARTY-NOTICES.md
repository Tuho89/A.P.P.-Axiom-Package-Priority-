# Third-party notices

Axiom Package Priority contains code ported from the project below.

## Green Curve

- Project: https://github.com/aufkrawall/green-curve
- Version: 0.31.0, commit 63c0e79b5f8fd5e8037179a5d109f54604306001
- License: MIT (full text below)

Ported from its C++ sources into `src/NvapiCurve.cs`:

- loading `nvapi64.dll` from the Windows system directory and resolving `nvapi_QueryInterface` (`source/nvapi_loader.cpp`, `source/nvapi_module_policy.h`, `source/main_runtime_nvml.cpp`)
- the NvAPI function IDs, the VF info, status and control buffer sizes, versions and offsets, and the per-architecture backend table (`source/gpu_core.h`, `source/vf_backends.cpp`)
- reading the VF curve with its per-point offsets (`source/gpu_backend.cpp`, `source/main_vf_info_cache.cpp`, `source/vf_point_mask_policy.h`, `source/vf_curve_units.h`, `source/vf_control_offsets_decode.h`)
- writing per-point offsets with batch passes, readback and per-point fallback, and resetting every offset to zero (`source/gpu_backend_curve_write.h`, `source/gpu_backend_reset_baseline.cpp`, `source/main_gpu_rollback.h`, `source/gpu_backend_apply.cpp`, `source/apply_correction_budget_policy.h`, `source/service_request_deadline_policy.h`)
- the VF offset range (`source/vf_offset_range_policy.h`, `source/vf_offset_range_runtime.h`, `source/main_runtime_nvml.cpp`, `source/nvml_clock_observation.h`, `source/nvml_exact_clock_control.h`, `source/gpu_backend.cpp`)
- matching NVML device 0 to an NvAPI GPU by PCI identity (`source/main_runtime_nvml_selection.h`, `source/gpu_selection_policy.h`, `source/gpu_adapter_identity.h`, `source/main_gpu_front.cpp`)
- the read-only checks of `--self-test` (`source/main_self_test.cpp`, `source/main_self_test_vf_mask.cpp`, `source/driver_self_test_policy.h`, `source/ui_main.cpp`)

The fake driver in `tests/NvapiCurveTests.cs` uses the same layouts.

NvAPI (`nvapi64.dll`) and NVML (`nvml.dll`) are not part of Axiom Package Priority; they are loaded from the installed NVIDIA driver.

### License

MIT License

Copyright (c) 2026 aufkrawall

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
