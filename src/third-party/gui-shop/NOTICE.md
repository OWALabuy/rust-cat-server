# GUI Shop Local Adaptation Notice

- **Upstream**: [GUI Shop on uMod](https://umod.org/plugins/gui-shop), `GUIShop.cs` v2.4.50 by Khan / OfficeEgg.
- **License**: MIT. Copyright (c) 2020 Nogrod. Retained in full below.
- **Deployment target**: `carbon/plugins/GUIShop.cs` (diff against the runtime copy before replacing so live hotfixes or upstream updates are never silently overwritten).

## Local Modifications Summary

- **Quota, Cooldown & Transaction Safety**:
  - Reject nonpositive buy/sell quantities and transactions exceeding remaining per-player quota; enforce 24-hour quota cooldowns and record only delivered units (`RecordPartialPurchase`) on partial native/provider/signal delivery.
  - Refund the buyer's purchase price (never buyback price) without world drops whenever slot checks, native/blueprint creation, or delivery fail—including `MakeBlueprint` products whose target `ItemDefinition` has no `ItemBlueprint` (`item.Remove()` + full unfulfilled `AddCurrency` refund).
  - Ignore late `ImageLibrary` callbacks after unload and permit `/shop` transactions while icon downloads finish.
  - Implement 3-state `ExistsDatafile` checks and `_dataLoadFailed` write-locks across all 9 `GUIShop` data files so deserialization failures never overwrite existing data with empty collections.
- **Challenge Signals & Configured Item Providers**:
  - Route `HeliChallenge` (`78802410101`–`78802410104`) and `TankChallenge` (`78802410201`–`78802410204`) signal purchases/buybacks through exact tier skin validation and readiness checks.
  - Support per-product `ItemProvider` (`CanShopBuy`, `CreateShopItem`, `IsShopItem`, `GetShopDisplayName`, and `UseProviderConditionFactor` -> `GetShopConditionFactor`) for custom plugins (`ExtendedRecycler`, `CatIndustrialRecycler`, `CatBuildSites`, custom medicines, etc.), and resolve custom PNG icons via `ServerItemIcons.GetIcon` when `Image` is empty.
- **Safe Recycling & Catalog Diagnostics (`ShopRecycling` Adapter)**:
  - Route `Safe recycling item keys` and `RequireExactIdentity` products through unified quoting (`GetRecyclingOffer`), enforcing exact identity, durability, `AllowCosmeticSkins` (only on base skin 0), `AllowNativeFoodMetadata` (`ItemModFoodSpoiling`), `AllowNativeFrequencyMetadata` (`ItemModSetFrequency`), and `OilRigCards` verification.
  - `CheckRecyclingCatalog` probes visible storefront purchases/sales, native factories, valid `MakeBlueprint` items, signals, and item providers without granting items or currency to players.
- **Wearable Backpacks, UI & Localization**:
  - Overflow non-backpack purchases into worn backpacks (`GetBackpackWithInventory()?.contents`) when main/belt containers are full, and emit native `note.inv` pickup banners.
  - Route UI labels, categories, limits, cooldowns, and announcements through `lang` (`ru*` -> Russian, `zh*` -> Simplified Chinese, fallback English), resolving vanilla item names via `Translate.GetServerTranslation` / `LangAPI` while preserving original shop item keys across commands and limits.

## Upstream License

MIT License

Copyright (c) 2020 Nogrod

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
