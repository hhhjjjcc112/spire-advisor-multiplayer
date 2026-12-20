# Multiplayer Solo-Seat Projection (local fork note)

This branch adds an opt-in `ObsEncoder.SoloPlayer` projection for multiplayer co-op runs.

- When `SoloPlayer == null` (all single-player runs), the encoder follows the original single/multi-seat paths unchanged; observation frames remain byte-identical to upstream `v1.9.0`.
- When `SoloPlayer` is set (multiplayer advice enabled), `Begin` sets `_nSeats = 1`, `SeatPlayer(0)` is the local player, and the local player's `ActingSeat`/action seats map to model seat `0`. Teammates remain as public ally rows (`Seat = -1`), while per-seat map/event/treasure vote bits are suppressed.
- `RealSeatOf(player)` indexes game-side per-seat tables such as `RewardsSetSynchronizer._rewardStates` and `CombatContext.Seats`. A player at real index 7 uses their own reward stack and hand playability cache even though the model sees seat 0.
- `FrameSource.Encode(scan, ...)` takes the entire scan, so normal requests and returns to a previous decision after a map peek both require the local multiplayer target. This keeps extended rosters out of the model's fixed four-seat tables. It temporarily masks `KnownDrawPositions` when the requested player is not local and restores the encoder in `finally`.
- `mod/HostSrc/SOURCES.sha256` remains the upstream/training parity baseline and is intentionally not rewritten for this local fork divergence; the changed files are listed in `SYNC_NOTES.md`.

Files carrying the projection guards (13):

- `ObsEncoder.cs`
- `ObsEncoder.Actions.cs`
- `ObsEncoder.Cards.cs`
- `ObsEncoder.Combat.cs`
- `ObsEncoder.Forecast.cs`
- `ObsEncoder.Items.cs`
- `ObsEncoder.Map.cs`
- `ObsEncoder.Options.cs`
- `ObsEncoder.PublicV2.cs`
- `ObsEncoder.Calc.cs`
- `ObsEncoder.Calc5.cs`
- `ObsEncoder.Calc6.cs` and `ObsEncoder.Calc6r6.cs`

The projection follows the guarded design discussed in upstream PR #9 (`ObsEncoder.SoloPlayer`), extended to the `v1.9.0` Calc6r6 files.
