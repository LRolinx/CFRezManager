# Archive and search checks

To verify [file conversion](../../README.en.md#file-conversion) on an archive, select a model LTA and choose **Convert**. Compare both LTA → LTB and LTA → LTC with the same loose input. Reopen the LTB and decompress the LTC before comparing.

[CF Rez Manager](../../README.en.md) · [搜索与解包](../../README.md#搜索与解包)

Run from the repository root on Windows with the .NET 8 SDK.

The [cf-rez smoke test](../cf-rez/README.md) also checks duplicate paths across archives, cache reuse, expired resource IDs, output permissions and comparisons against a second directory through stdio.
It tests MI prefix boundaries and distinguishes identical motion library copies from conflicting ones.

```powershell
dotnet run --project .\tools\ArchiveCheck -c Release
```

The check creates a temporary folder, packs a nested directory and compares extracted files byte for byte. Cases include an empty file, a file larger than the copy buffer, bounded reads, a truncated archive and a replacement archive at the same path. The fixture folder is removed on exit.

Search checks cover a locked archive, reopening it after release, case-insensitive terms across paths and filenames, type filtering, cancellation and result order across 140,000 entries. No game installation is required. The release workflow runs this check before publishing.

For models with materials or animations in other archives, use the [Blender transfer check](../NativeSkinCheck/README.md#check-a-blender-transfer) with the full resource tree.

The other checks cover [character contexts](../CharacterArmCheck/README.md), [LTB structure](../LtbStructureAudit/README.md), [native skin bindings](../NativeSkinCheck/README.md) and [texture selection](../TextureCopyCheck/README.md).
