# Changelog

## v0.5.2

- **Retro-propulsive landing:** removed the old `RadialOut` vertical-drop phase. `LandingController` now stays in surface-relative `Retrograde` for the whole descent and tracks a safe total-speed envelope with throttle, aiming for a soft touchdown.
- Added `LandingPhase.PoweredDescent` and the off-line point-mass sanity simulation used while developing the new throttle law.
- Added the optional **KSPShipGenerator 1.1.2** companion workflow for target-driven rocket generation in the VAB (separate GPL-3.0 mod; not bundled).
- Added the VAB **NavPilot 动作组自动配置** tool: fills stock custom action groups 1–3 (engine master toggle, deploy solar/radiator/antenna, deploy parachutes) and can clear custom 1–10 assignments.
- Updated README/design docs to v0.5.2.

## v0.5.1

- Fixed the SAS-caused false abort during burns. The burn phase never pauses or aborts purely because stock SAS drops `Maneuver` mode; it continues while trying to restore SAS and relies on actual thrust-direction, no-thrust and delta-v guards.
- Fixed automatic staging. KSP's `VesselDeltaV.OperatingStageInfo` does not contain the current stage in the multi-list mode used here, so the old check never staged. Staging is now based on actual ignited thrust plus whether lower stages still have delta-v.
- Added a 5 s zero-thrust grace and `Landing diagnostics` for the landing stages.
- Tightened burn cutoff tolerance from 0.1–0.5 m/s to 0.02–0.1 m/s.

## v0.5.0

- Added a standalone **自动着陆** mode for current, airless bodies (orbit or suborbital start).
- Landing uses stock SAS with time-limited recovery instead of treating a mode change as an immediate fatal condition.
- Added RCS-free automatic staging support to the executor and the landing controller.

## v0.4.0

- Conservative automatic staging helper driven by KSP's stage delta-v data.
- Node executor pre-aligns with SAS before warp, warps to ignition minus 10 s and retries stalled auto-warp.
- Safer transfer planning: verify actual lowest approach and reject unsafe windows.
- Capture always targets the requested final altitude; final circularization is re-planned from the actual captured orbit.

## Earlier versions

- v0.3.x: destination-driven multi-leg transfer planner, Chinese toolbar UI, Sun self-parent loop protection, cached route previews, reflection bindings to KSP `TransferTypeSimple`.
- v0.2 / v0.1: current-body circular-orbit planner and maneuver-node executor prototype.
