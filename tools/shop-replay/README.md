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

## shops mode

```powershell
dotnet run -c Release --project tools/shop-replay -- shops <GameData.db> <decisions folder or dump.jsonl> <builds.json> [--all] [--dump <dump.jsonl>]
```

Runs `ShopActionAdvisor.Recommend` on every recorded shop twice: with the earlier numbers
(minimum 10%, median fallback 2, no hero mix) and with the table in the mod. Prints counts by
rule, time per shop, predicted vs actual odds of a wanted card at that merchant, every changed
suggestion ("before -> after") and every new buy. Economy cards are not priced here (no card
effects outside the game), so economy rows never fire in this mode.

`--dump` writes one line per shop (hero, day, hour, gold, income, level, encounter, free board and
stash slots, shop cards with price, size and name, owned card templates and names, skill templates).
Unknown values stay null. Pass the dump file instead of the folder to replay it.
