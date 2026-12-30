# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.4.0] - 2026-12-30

- Added: behaviour trees

## [1.4.0] - 2026-12-30

- Added: `MASS4.Graph.Behaviour`
- Added: `IDataPlane` r/w blackboard variables
- Fixed: variable reads and graph outputs coerce to the type they connect to

## [1.3.0] - 2026-12-16

- Added: nuke build workflows

## [1.2.0] - 2026-11-04

- Added: `IDataflowModule`, `IControlModule` and `IStateModule` compose generated modules #11
- Added: `Diagnostic.Related` lists every element of a finding #13
- Changed: unify shared NUKE builds.
- Changed: `MASS4.StableIdentity` package and namespace #7
- Fixed: modules sharing built-in prerequisites, or added twice, register once #11

## [1.1.0] - 2026-10-29

### Added

- Added: Typed port declarations and typed triggers #11
- Added: Node groups #12
- Added: Generated backends #19
- Added: `DataflowFrame` and `StateFrame` abstract the storage #19
- Added: Analyzer package #20
- Fixed: commands store signal-valued annotations under the signal's current identity

## [1.0.0] - 2026-10-26

- First commit

[Unreleased]: https://github.com/MASS4ORG/Graph/compare/v1.4.0...HEAD
[1.4.0]: https://github.com/MASS4ORG/Graph/compare/v1.3.0...v1.4.0
[1.3.0]: https://github.com/MASS4ORG/Graph/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/MASS4ORG/Graph/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/MASS4ORG/Graph/compare/v1.0.0...v1.1.0
