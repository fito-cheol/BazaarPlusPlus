# shop-replay

Runs the mod's real Core shop code (`MerchantPool`, `NextShopOdds`, `ShopActionAdvisor`) on the
game's data file and recorded shop inputs, and compares with expected values. Use it to check any
change to the shop suggestions. The game data file and the records are not committed.

```powershell
dotnet run -c Release --project tools/shop-replay -- "$env:USERPROFILE\AppData\LocalLow\Tempo Storm\The Bazaar\prod\cache\GameData.db" cases.json lib.json
```

- `cases.json`: shop inputs (hero, day, skills, owned items, wallet + income, optional expected average).
- `lib.json`: ten-win builds by hero.
- `--mod-names`: use the hero name the mod passes (e.g. `TheDragons`) instead of the card-data name.

Exit code 0 means no errors and no difference from the expected values.
