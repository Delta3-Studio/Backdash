; Unshipped analyzer release
; https://github.com/dotnet/roslyn/blob/main/src/RoslynAnalyzers/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
BDSH001 | Backdash.Serialization | Error | Binary serializer type must be partial
BDSH002 | Backdash.Serialization | Warning | Member type is not supported by the binary serializer generator
BDSH003 | Backdash.Serialization | Warning | Init-only member is not serialized
BDSH004 | Backdash.Serialization | Warning | Multiple binary serializers for the same type
