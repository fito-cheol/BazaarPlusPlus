# Choice guide prototype

Replay/training estimate only. Live ranked advice is disabled by default
(`live_ranked_advice_enabled: false` in the exported JSON).

Data source is BazaarPlusPlus's existing internal data collection, read directly at
click time: the live-card reader (`LiveCardSnapshotRead.Read(LiveCardSnapshotReader.Walk, ...)`,
the same source `LiveBuildPanel.Open` uses), the run snapshot probe
(`IRunSnapshotProbe`), and the ten-win recommendation repository
(`BuildRecommendationRepository`). It is not screenshot/image recognition and not
panel-render capture; the LiveBuild panel does not need to be opened first.
Candidate template IDs are derived from the current board + stash + shop.

Percentages are `estimated_ten_win_rate_percent`: a ten-win corpus rate derived from
`BuildRecommendation.TenWinRateBps` (or ten-win/completed run counts). They are not
calibrated next-PvP win probabilities. Missing corpus data is exported as `null`
(unknown), never invented.

Flow: use the settings dock action "Export choice guide (training)". The JSON lands in
`BazaarPlusPlusV6/ChoiceGuide/` with template IDs and run basics only — no account IDs
or names.

The export also writes `archetype-guide-*.html` next to the JSON and embeds an
`archetype_guide` section in the JSON: Season 20 builds grouped by hero ->
archetype axis (e.g. Mak Relic/Burn/Poison, Weapon/Crit/Flying/Lifesteal;
The Dragons Slow/Tempo, Burn/Instrument) -> builds, with shared items on each
axis highlighted and early-pick priority listed. Item tiles are styled names
only (no external images). Practice/review only; live ranked advice stays
disabled.
