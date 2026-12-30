using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;
using CSharpFar.Core.Services;
using CSharpFar.Tests.Fakes;

namespace CSharpFar.Tests;

public sealed class PanelSelectionSummaryTests
{
    [Fact]
    public void SelectionAndRefreshUseTheSameSummaryAndRetainVolumeAndCursor()
    {
        const string root = @"C:\Work";
        var folder = new FilePanelItem { Name = "Folder", FullPath = root + @"\Folder", IsDirectory = true };
        var first = new FilePanelItem { Name = "one.txt", FullPath = root + @"\one.txt", IsDirectory = false, Size = 10 };
        var second = new FilePanelItem { Name = "two.txt", FullPath = root + @"\two.txt", IsDirectory = false, Size = 20 };
        var fs = new FakeFileSystemService();
        fs.AddDirectory(root, folder, first, second);

        var volume = new VolumeSpaceInfo { Path = root, FreeBytesAvailable = 100, TotalBytes = 200 };
        var builder = new PanelViewBuilder(fs, new PanelSortService(),
            volumeInfo: new FixedVolumeInfo(volume), pathSemantics: new WindowsPanelPathSemantics());
        var controller = TestPanelControllerFactory.Create(builder);
        var state = new FilePanelState();
        var options = new AppSettings.PanelOptionsSettings { ShowFreeSize = true, SelectFolders = true };

        controller.LoadDirectory(state, root, options);
        Assert.Equal(3, state.Summary!.VisibleItemCount);
        Assert.Equal(30, state.Summary.TotalFileSize);
        Assert.Same(volume, state.Summary.VolumeSpace);

        controller.ToggleSelectAll(state, options);
        Assert.Equal(3, state.Summary!.SelectedCount);
        Assert.Equal(30, state.Summary.SelectedFileSize);
        Assert.Same(volume, state.Summary.VolumeSpace);
        Assert.Equal(2, state.Summary.FileCount);
        Assert.Equal(1, state.Summary.DirectoryCount);
        Assert.DoesNotContain(state.Items[0].Location, state.SelectedLocations);
        Assert.True(controller.SetCursorByLocation(state, first.Location, 10));

        fs.AddDirectory(root, folder, first);
        controller.RefreshDirectory(state, 10, options);

        Assert.Equal(2, state.Summary!.VisibleItemCount);
        Assert.Equal(2, state.Summary.SelectedCount);
        Assert.Equal(10, state.Summary.SelectedFileSize);
        Assert.Equal(10, state.Summary.TotalFileSize);
        Assert.Same(volume, state.Summary.VolumeSpace);
        Assert.DoesNotContain(second.Location, state.SelectedLocations);
        Assert.Equal(first.Location, controller.CurrentItem(state)!.Location);
    }

    private sealed class FixedVolumeInfo(VolumeSpaceInfo volume) : IVolumeInfoService
    {
        public VolumeSpaceInfo GetSpaceInfo(string path) => volume;
    }
}
