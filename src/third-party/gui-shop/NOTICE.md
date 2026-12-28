# GUI Shop local quota fix

- Upstream: [GUI Shop on uMod](https://umod.org/plugins/gui-shop), installed runtime file `carbon/plugins/GUIShop.cs` v2.4.50 by Khan / OfficeEgg, copied on 2026-09-25 before modification.
- License: MIT. Copyright (c) 2020 Nogrod. The copyright and license notice below is retained with this local copy.
- Local changes: reject nonpositive buy/sell quantities; reject a transaction whose full quantity exceeds the remaining per-player item quota; enforce active quota cooldown after the counter resets; start the 24-hour cooldown when a successful transaction fills the quota; ignore a late ImageLibrary callback from an unloaded instance, and permit `/shop` transactions while image downloads finish. Four challenge signal purchases call `HeliChallenge.CreateSignal`, verify the tier skin, deliver to inventory, and refund undelivered quantities; sales match the tier skin. These changes keep the existing data files and config schema.
- 2026-09-28 tank integration: tank smoke purchases (skins 78802410201–78802410204) check `TankChallenge.IsRewardReady` before charging, call `CreateSignal` and reuse the existing partial-delivery refund path. Other products and the upstream license remain as before. Tank buyback matches item shortname and exact skin; the incremental catalog tool adds only the four approved rows.
- 2026-09-30 economy/cleanup adapter: configurable `Safe recycling item keys` route approved ordinary and dedicated-card sales through the independently implemented `ShopRecycling` module; authorized category membership, current price hooks, currency, identity and caps are checked before quoting. `/shop` gains a preview entry for main-inventory cleanup. The local Rust API compatibility adjustment caches `MonumentInfo` objects at initialization and uses public `Item.Remove()` cleanup instead of internal `DoRemove()` calls. Failed vanilla item delivery refunds the purchase price instead of the buyback price. Existing smoke purchase integrations remain intact. No upstream code is copied into the self-developed module.
- The shop cleanup button and adapter failures use GUIShop language keys. The inventory-only button is independently implemented in ShopRecycling, without changing Quick Sort or Sort Button.
- 2026-10-03 cosmetic recycling: per-product `AllowCosmeticSkins` accepts ordinary cosmetic IDs and vanilla redirect definitions at the base price; dedicated nonzero product skins remain exact. Safe-product Sell All counts now come from the same quoting engine, excluding special names/metadata. Existing oil-card and eight challenge signal identities are preserved.
- 2026-10-09 configured item providers: per-product `ItemProvider` calls the named plugin to create and identify special inventory items. Validate all units before delivery; refund undelivered units at the purchase price. Provider-backed manual recycling keeps exact shortname/skin and plugin name/metadata checks; ordinary names and oil/smoke checks stay protected.
- 2026-10-09 medicine providers: optional `CanShopBuy` readiness is checked before currency debit. Per-product `UseProviderConditionFactor` requests a finite positive remaining-value ratio from the configured provider; missing/invalid ratios reject recycling. Ordinary durability and dedicated identity rules remain. The recycling catalog probe also validates full-value provider items.
- 2026-10-10 agricultural products: optional per-product `RequireExactIdentity` additionally checks native item ID, shortname and exact skin before quoting, overriding cosmetic/redirect acceptance for that product. Native teas use skin 0 and reject custom names, instance data and blueprints through the existing safe single/bulk selling path. Exact products keep that path even if accidentally removed from the safe list, failing closed instead of reverting to upstream loose identity checks; provider medicines and dedicated signals/cards retain their existing validation.
- 2026-10-10 native food metadata: configurable `AllowNativeFoodMetadata` is limited to exact non-provider products with a native `ItemModFoodSpoiling` component. Validate positive bounded expiry and finite nonnegative cold-storage timers; reject integer, blueprint and linked-entity data. Native teas keep metadata rejection. Catalog probes create unowned native samples and remove them to verify actual native factory metadata without giving items or currency to players.
- 2026-10-10 native C4 correction: per-product `AllowNativeFrequencyMetadata` accepts only the integer frequency field on exact non-provider definitions containing native `ItemModSetFrequency`; reject extra float/timer, blueprint and linked-entity data. C4 was previously rejected because its native factory always creates this metadata. Other metadata profiles remain unchanged. Sell All with zero eligible stock now reports a localized inventory eligibility message before entering the quantity-based transaction path.
- 2026-10-10 purchase-only medicines: catalog diagnostics also probe enabled provider purchases outside the safe buyback list, checking readiness, actual item identity and full value before removing the unowned samples. This covers purchase-only respawn medicines without enabling their resale or changing purchase transactions.
- 2026-10-10 storefront audit: expand diagnostics to all visible purchases/sales, native factories and exact legacy signal tiers. Insufficient slots now refund the purchase price; failed native creation/delivery reports failure and refunds without world drops. Partial native/provider/signal delivery records only delivered units against the existing quota, cooldown and purchase hook. Partial legacy sales preserve the remaining name/skin and remove unowned split items. Buy All computes per-unit affordability with capacity/quota/overflow bounds; zero configured condition uses the native full condition. No catalog prices or default cleanup rules change.
- Deployment target: `carbon/plugins/GUIShop.cs`. Compare the runtime file against this copy before replacing it; upstream updates must be reapplied and verified rather than silently overwritten.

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

- The shop routes labels, category names, descriptions, cooldowns, limits and transaction messages through `lang`. `ru*` uses Russian, `zh*` uses Simplified Chinese and other locales use English. Shop opening announcements use each recipient’s language. The Buy All prompt accounts for insufficient funds, purchase limits and missing inventory space. The quick-sale button sits beside the page controls.
- Provider-backed items query optional `GetShopDisplayName(shortname, skin, userId)` when available; native vanilla items resolve official client item translations directly via Rust's `Translate.GetServerTranslation` (with optional LangAPI and configured display-name fallbacks) without embedding hardcoded item translation tables in source.
- The UI passes the original shop item key through buy/sell commands, cooldowns, and limit resets so products with a separate display name stay consistent across display, cooldown, quota, and settlement logic.
- Wearable backpack overflow & native inventory banners: allow shop purchases (native items excluding backpack items, challenge signals, and provider items) to overflow into the player's worn small/large backpack when main/belt slots are full, and emit native `note.inv` gain banners on delivery.
