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

In game, the guide lives in the Ten-Win Builds panel ("Archetype guide" button).
The settings-dock export button was removed. `ChoiceGuideExportService` still writes
the JSON and a self-contained `archetype-guide-*.html` (card art embedded from the
installer's card catalog); tests use it to regenerate
`artifacts/archetype-guide/archetype-guide.html` without the game.
Practice/review only; live ranked advice stays disabled.
