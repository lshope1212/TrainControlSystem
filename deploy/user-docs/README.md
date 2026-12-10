# User documentation for the release

Put the customer-facing user help documents here (for example `User_Manual.pdf`).

`deploy/BuildRelease.ps1` packages every file in this folder except this README:

- installed with the **Documentation and sample schedules** component, into `<installation folder>\Documentation`;
- copied to `deploy/out/dist/User Documentation` next to the installer.

The installation manual is not kept here: its source and generated files are in `deploy/manual`.
