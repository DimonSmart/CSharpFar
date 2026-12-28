using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;

namespace CSharpFar.FileSystem;

// Identity values belong to providers, not the operating system running the
// UI. Comparing a remote account with Windows path rules can conflate two
// different case-sensitive remote namespaces.
internal static class ProviderContainerIdentity
{
    internal static bool Same(IFilePanelSource first, IFilePanelSource second) =>
        first.SourceId == second.SourceId ||
        first is IFileProviderPhysicalIdentity a && second is IFileProviderPhysicalIdentity b &&
        string.Equals(a.PhysicalIdentity, b.PhysicalIdentity, StringComparison.Ordinal);

    internal static bool CanRenameBetween(IFilePanelSource source, IFilePanelSource destination) =>
        source.SourceId == destination.SourceId ||
        Same(source, destination) &&
        source.Capabilities.HasFlag(PanelProviderCapabilities.MoveFrom) &&
        destination.Capabilities.HasFlag(PanelProviderCapabilities.MoveTo);
}
