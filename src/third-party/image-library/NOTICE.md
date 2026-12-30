# Image Library Local Adaptation Notice

- **Upstream**: [Image Library on uMod](https://umod.org/plugins/image-library), `ImageLibrary.cs` v2.0.69 by Absolut & k1lly0u.
- **Source URL**: `https://umod.org/plugins/image-library.cs`
- **Original SHA-256 (v2.0.69)**: `bca3576ea71e15f86957f8d86e14e7a1a0fe022e1d18d193c0153b4e16e3922a`
- **Deployment target**: `carbon/plugins/ImageLibrary.cs` (diff against the runtime copy before replacing so upstream updates or live hotfixes are never silently overwritten).

## Local Modifications Summary

- **Inbuilt Skin Manifest Reliability (`LoadInbuiltSkinLookup`)**:
  - Switch the hardcoded `il_inbuilt_skins.json` manifest URL from `https://raw.githubusercontent.com/k1lly0u/Oxide/master/il_inbuilt_skins.json` (which frequently fails with `Connection reset by peer` on mainland China links) to `https://cdn.jsdelivr.net/gh/k1lly0u/Oxide@master/il_inbuilt_skins.json`.
  - Guard the `webrequest.Enqueue` callback against non-200 HTTP codes, empty responses, invalid JSON, and null `ItemSkinDirectory.Instance` so transient network issues log a clean warning instead of throwing a `NullReferenceException`.
  - Keep original author, version, API, permissions, commands, and remaining upstream logic unchanged.
