#### 0.1.0 TBD ####

* Actor design: one actor per source that can be polled, and can fail, on its own. Each actor owns its timer, and the dashboard sends frames to the window through an actor on Akka's synchronized dispatcher. See `docs/design.md`.
* Upgraded to Akka.NET 1.6
* Native AOT published in CI on win-x64, linux-x64, osx-arm64 and osx-x64
* Placeholder readers report "n/a" until the Linux, Windows and macOS readers land
