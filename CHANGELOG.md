# Changelog
All notable changes to this package will be documented in this file.

The format is based on [Keep a Changelog](http://keepachangelog.com/en/1.0.0/)
and this project adheres to [Semantic Versioning](http://semver.org/spec/v2.0.0.html).

<!-- Headers should be listed in this order: Added, Changed, Deprecated, Removed, Fixed, Security -->
## [Unreleased]

### Added
- Descriptions for every setting, public member, parameter and return value, and a public property for every setting.
- Each object tool has an Offered setting, which turns it off for the model.

### Changed
- The package and its sample are titled CART; the package name, namespace and URLs are still cart_sw2449.
- The 28 runtime scripts are now six components: `GptLiveSession`, `Orb`, `OrbTopics`, `ObjectTools`, `Room` and `OrbUI`. The former components, such as `OrbPlacement` or `RoomTable`, are sections of them in the Inspector and properties in code, such as `orb.placement` or `room.table`. Scenes and prefabs made with 0.1.0 need these components added anew, and code that used `GetComponent` for a former component must get it from its new component.
- Public properties and events are camelCase, such as `isConnected` and `sessionStarted` on `GptLiveSession`.
- A tool of your own derives from `GptLiveTool` as before, but is now a section of a component derived from `AgentPartHost` rather than a component itself.

## [0.1.0] - 2026-12-15

### Added
- CART: the agent orb and its live voice session, topics, tools that act on the table's objects, subtitles and topic summaries, and the room's table and passthrough, in Runtime/; the sample scene in Samples~/cart_sw2449.
