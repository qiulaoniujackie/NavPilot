# Third-party references and optional companion

NavPilot's own source code does not bundle or require third-party mod assemblies. The following projects were used as references or are distributed separately.

## MechJeb2

- Project: https://github.com/MuMech/MechJeb2
- Used as a design/API reference only: `MechJebModuleNodeExecutor`, `MechJebModuleLandingAutopilot`, `MechJebModuleAttitudeController`.
- NavPilot does not call into MechJeb and does not include its compiled code or source copies.

## KSPShipGenerator (optional, separate installation)

- Project: https://github.com/Pyrojen/KSPShipGenerator
- Version tested as a companion: 1.1.2
- License: GPL-3.0 (the release archive includes `LICENSE.md`).
- It is **not part of NavPilot** and is not included in NavPilot's source repository or release archive. It can be downloaded and installed separately to `GameData/KSPShipGenerator`.
- Its VAB **Ship Generator** window designs complete rockets for a chosen destination and puts the result on the VAB floor. NavPilot's optional VAB helper only fills stock custom action groups on the craft currently on the editor floor.

## KSP-AutoCraft (not installed)

- Project: https://github.com/fubuki11/KSP-AutoCraft
- MIT-licensed LLM-oriented design assistant reviewed as an alternative. It requires KSP AI Hub, an external Python runtime and model credentials, so it is not part of the current distribution.
