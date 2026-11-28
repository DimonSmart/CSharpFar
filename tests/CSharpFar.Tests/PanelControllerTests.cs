using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Controllers;
using CSharpFar.Core.Models;
using CSharpFar.Core.Services;
using CSharpFar.Tests.Fakes;

namespace CSharpFar.Tests;

public class PanelControllerTests
{
    private const string Root = @"C:\Root";
    private const string Sub1 = @"C:\Root\Sub1";

    private static (PanelController ctrl, FilePanelState state) MakePanel(int itemCount = 10)
    {
        var fs = new FakeFileSystemService();
        var items = Enumerable.Range(0, itemCount)
            .Select(i => new FilePanelItem
            {
                Name = $"file{i:D2}.txt",
                FullPath = $@"{Root}\file{i:D2}.txt",
                IsDirectory = false,
                Size = i * 100,
            })
            .ToArray();

        fs.AddDirectory(Root, items);
        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs));
        var state = new FilePanelState { CurrentDirectory = Root };
        ctrl.LoadDirectory(state, Root);
        return (ctrl, state);
    }

    private static FilePanelItem FileItem(string name) =>
        new()
        {
            Name = name,
            FullPath = $@"{Root}\{name}",
            IsDirectory = false,
        };

    private static FilePanelItem ParentItem() =>
        new()
        {
            Name = "..",
            FullPath = @"C:\",
            IsDirectory = true,
            IsParentDirectory = true,
        };

    // ── LoadDirectory ─────────────────────────────────────────────────────────

    [Fact]
    public void LoadDirectory_PopulatesItems()
    {
        var (ctrl, state) = MakePanel(5);
        Assert.Equal(5, state.Items.Count);
        Assert.Equal(Root, state.CurrentDirectory);
    }

    [Fact]
    public void LoadDirectory_ResetsCursorAndScroll()
    {
        var (ctrl, state) = MakePanel(10);
        state.CursorIndex = 5;
        state.ScrollOffset = 3;

        ctrl.LoadDirectory(state, Root);

        Assert.Equal(0, state.CursorIndex);
        Assert.Equal(0, state.ScrollOffset);
    }

    [Fact]
    public void LoadDirectory_ClearsSelection()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(Root,
            new FilePanelItem { Name = "file.txt", FullPath = Root + @"\file.txt", IsDirectory = false });
        fs.AddDirectory(Sub1,
            new FilePanelItem { Name = "other.txt", FullPath = Sub1 + @"\other.txt", IsDirectory = false });

        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs));
        var state = new FilePanelState { CurrentDirectory = Root };
        ctrl.LoadDirectory(state, Root);
        state.SelectedLocations.Add(PanelLocation.Local(Root + @"\file.txt"));

        ctrl.LoadDirectory(state, Sub1);

        Assert.Empty(state.SelectedLocations);
    }

    [Fact]
    public void ReplaceContent_WhenCurrentItemDisappears_ClampsPreviousCursorIndex()
    {
        var (ctrl, state) = MakePanel(5);
        state.CursorIndex = 3;
        state.ScrollOffset = 2;
        var content = new PanelContent(
            PanelLocation.SearchResult(Root),
            [FileItem("a.txt"), FileItem("b.txt")],
            PanelProviderCapabilities.SearchResults);

        ctrl.ReplaceContent(state, content, visibleRows: 5, preserveCurrentItem: true);

        Assert.Equal(1, state.CursorIndex);
        Assert.Equal(0, state.ScrollOffset);
    }

    [Fact]
    public void ReplaceContent_WhenCurrentItemStillExists_PreservesCursorAndScroll()
    {
        var (ctrl, state) = MakePanel(20);
        state.CursorIndex = 10;
        state.ScrollOffset = 7;
        var content = new PanelContent(
            PanelLocation.SearchResult(Root),
            Enumerable.Range(0, 20).Select(i => FileItem($"file{i:D2}.txt")),
            PanelProviderCapabilities.SearchResults);

        ctrl.ReplaceContent(state, content, visibleRows: 5, preserveCurrentItem: true);

        Assert.Equal("file10.txt", ctrl.CurrentItem(state)?.Name);
        Assert.Equal(7, state.ScrollOffset);
        Assert.Equal(PanelContentKind.Virtual, state.ContentKind);
    }

    [Fact]
    public void ReplaceContent_UsesPanelLocationBeforeFullPathForIdentity()
    {
        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(new FakeFileSystemService()));
        var state = new FilePanelState { CurrentDirectory = Root };
        var retainedSourceId = new PanelSourceId("virtual-a");
        state.Items.Add(new FilePanelItem
        {
            Name = "current.txt",
            FullPath = @"C:\same\current.txt",
            SourceId = retainedSourceId,
            IsDirectory = false,
        });

        var content = new PanelContent(
            PanelLocation.SearchResult(Root),
            [
                new FilePanelItem { Name = "other.txt", FullPath = @"C:\same\current.txt", SourceId = new PanelSourceId("virtual-b"), IsDirectory = false },
                new FilePanelItem { Name = "current.txt", FullPath = @"C:\same\current.txt", SourceId = retainedSourceId, IsDirectory = false },
            ],
            PanelProviderCapabilities.SearchResults);

        ctrl.ReplaceContent(state, content, visibleRows: 5, preserveCurrentItem: true);

        Assert.Equal(retainedSourceId, ctrl.CurrentItem(state)?.SourceId);
    }

    [Fact]
    public void LoadDirectory_DoesNotChangeStateWhenReadFails()
    {
        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(new ThrowingFileSystemService()));
        var state = new FilePanelState { CurrentDirectory = Root };
        state.Items.Add(new FilePanelItem { Name = "old.txt", FullPath = Root + @"\old.txt", IsDirectory = false });
        state.SelectedLocations.Add(PanelLocation.Local(Root + @"\old.txt"));
        state.CursorIndex = 3;
        state.ScrollOffset = 2;

        Assert.Throws<IOException>(() => ctrl.LoadDirectory(state, Sub1));

        Assert.Equal(Root, state.CurrentDirectory);
        Assert.Single(state.Items);
        Assert.Equal("old.txt", state.Items[0].Name);
        Assert.Contains(PanelLocation.Local(Root + @"\old.txt"), state.SelectedLocations);
        Assert.Equal(3, state.CursorIndex);
        Assert.Equal(2, state.ScrollOffset);
    }

    [Fact]
    public void RefreshDirectory_PreservesExistingSelection()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(Root,
            new FilePanelItem { Name = "a.txt", FullPath = Root + @"\a.txt", IsDirectory = false },
            new FilePanelItem { Name = "b.txt", FullPath = Root + @"\b.txt", IsDirectory = false });

        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs));
        var state = new FilePanelState { CurrentDirectory = Root };
        ctrl.LoadDirectory(state, Root);
        state.SelectedLocations.Add(PanelLocation.Local(Root + @"\a.txt"));
        state.SelectedLocations.Add(PanelLocation.Local(Root + @"\b.txt"));

        fs.AddDirectory(Root,
            new FilePanelItem { Name = "a.txt", FullPath = Root + @"\a.txt", IsDirectory = false },
            new FilePanelItem { Name = "c.txt", FullPath = Root + @"\c.txt", IsDirectory = false });

        ctrl.RefreshDirectory(state, visibleRows: 10);

        Assert.Contains(PanelLocation.Local(Root + @"\a.txt"), state.SelectedLocations);
        Assert.DoesNotContain(PanelLocation.Local(Root + @"\b.txt"), state.SelectedLocations);
        Assert.Single(state.SelectedLocations);
    }

    [Fact]
    public void RefreshDirectory_WhenCurrentItemRemoved_MovesCursorToNextItem()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(Root, FileItem("a.txt"), FileItem("b.txt"), FileItem("c.txt"));
        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs));
        var state = new FilePanelState { CurrentDirectory = Root };
        ctrl.LoadDirectory(state, Root);
        state.CursorIndex = 1;

        fs.AddDirectory(Root, FileItem("a.txt"), FileItem("c.txt"));

        ctrl.RefreshDirectory(state, visibleRows: 10);

        Assert.Equal(1, state.CursorIndex);
        Assert.Equal("c.txt", ctrl.CurrentItem(state)?.Name);
    }

    [Fact]
    public void RefreshDirectory_WhenLastItemRemoved_MovesCursorToPreviousItem()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(Root, FileItem("a.txt"), FileItem("b.txt"), FileItem("c.txt"));
        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs));
        var state = new FilePanelState { CurrentDirectory = Root };
        ctrl.LoadDirectory(state, Root);
        state.CursorIndex = 2;

        fs.AddDirectory(Root, FileItem("a.txt"), FileItem("b.txt"));

        ctrl.RefreshDirectory(state, visibleRows: 10);

        Assert.Equal(1, state.CursorIndex);
        Assert.Equal("b.txt", ctrl.CurrentItem(state)?.Name);
    }

    [Fact]
    public void RefreshDirectory_WhenOnlyParentDirectoryRemains_MovesCursorToParentDirectory()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(Root, ParentItem(), FileItem("a.txt"));
        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs));
        var state = new FilePanelState { CurrentDirectory = Root };
        ctrl.LoadDirectory(state, Root);
        state.CursorIndex = 1;

        fs.AddDirectory(Root, ParentItem());

        ctrl.RefreshDirectory(state, visibleRows: 10);

        Assert.Equal(0, state.CursorIndex);
        Assert.Equal("..", ctrl.CurrentItem(state)?.Name);
    }

    [Fact]
    public void RefreshDirectory_WhenDirectoryBecomesEmpty_ResetsCursorAndScroll()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(Root, FileItem("a.txt"));
        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs));
        var state = new FilePanelState { CurrentDirectory = Root };
        ctrl.LoadDirectory(state, Root);
        state.CursorIndex = 0;
        state.ScrollOffset = 10;

        fs.AddDirectory(Root);

        ctrl.RefreshDirectory(state, visibleRows: 10);

        Assert.Equal(0, state.CursorIndex);
        Assert.Equal(0, state.ScrollOffset);
    }

    [Fact]
    public void RefreshDirectory_WhenCurrentItemStillExists_KeepsCursorOnSameItem()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(Root, FileItem("a.txt"), FileItem("b.txt"), FileItem("c.txt"));
        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs));
        var state = new FilePanelState { CurrentDirectory = Root };
        ctrl.LoadDirectory(state, Root);
        state.CursorIndex = 1;

        fs.AddDirectory(Root, FileItem("a.txt"), FileItem("b.txt"), FileItem("d.txt"));

        ctrl.RefreshDirectory(state, visibleRows: 10);

        Assert.Equal("b.txt", ctrl.CurrentItem(state)?.Name);
    }

    // ── MoveCursor ────────────────────────────────────────────────────────────

    [Fact]
    public void MoveCursor_Down_IncrementsCursor()
    {
        var (ctrl, state) = MakePanel(10);
        ctrl.MoveCursor(state, +1, 10);
        Assert.Equal(1, state.CursorIndex);
    }

    [Fact]
    public void MoveCursor_DoesNotGoAboveZero()
    {
        var (ctrl, state) = MakePanel(10);
        ctrl.MoveCursor(state, -5, 10);
        Assert.Equal(0, state.CursorIndex);
    }

    [Fact]
    public void MoveCursor_DoesNotGoBeyondLastItem()
    {
        var (ctrl, state) = MakePanel(5);
        ctrl.MoveCursor(state, +100, 10);
        Assert.Equal(4, state.CursorIndex);
    }

    [Fact]
    public void MoveCursor_AdjustsScrollDownWhenCursorExitsView()
    {
        var (ctrl, state) = MakePanel(20);
        ctrl.MoveCursor(state, +10, 5); // visible=5, cursor=10 → scrollOffset should be 6

        Assert.Equal(10, state.CursorIndex);
        Assert.True(state.ScrollOffset <= state.CursorIndex);
        Assert.True(state.CursorIndex < state.ScrollOffset + 5);
    }

    [Fact]
    public void MoveCursor_AdjustsScrollUpWhenCursorExitsView()
    {
        var (ctrl, state) = MakePanel(20);
        // Move down first
        state.CursorIndex = 15;
        state.ScrollOffset = 12;

        ctrl.MoveCursor(state, -10, 5); // cursor = 5

        Assert.Equal(5, state.CursorIndex);
        Assert.Equal(5, state.ScrollOffset);
    }

    [Fact]
    public void NormalizeCursor_WhenCursorIsOutOfRange_ClampsToLastItem()
    {
        var (ctrl, state) = MakePanel(2);
        state.CursorIndex = 10;

        ctrl.NormalizeCursor(state, visibleRows: 10);

        Assert.Equal(1, state.CursorIndex);
    }

    [Fact]
    public void NormalizeCursor_WhenItemsEmpty_ResetsCursorAndScroll()
    {
        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(new FakeFileSystemService()));
        var state = new FilePanelState { CurrentDirectory = Root };
        state.CursorIndex = 10;
        state.ScrollOffset = 10;

        ctrl.NormalizeCursor(state, visibleRows: 10);

        Assert.Equal(0, state.CursorIndex);
        Assert.Equal(0, state.ScrollOffset);
    }

    [Fact]
    public void NormalizeCursor_WhenCursorOutsideViewport_AdjustsScrollOffset()
    {
        var (ctrl, state) = MakePanel(20);
        state.CursorIndex = 10;
        state.ScrollOffset = 0;

        ctrl.NormalizeCursor(state, visibleRows: 5);

        Assert.True(state.ScrollOffset <= state.CursorIndex);
        Assert.True(state.CursorIndex < state.ScrollOffset + 5);
    }

    // ── MoveToFirst / MoveToLast ──────────────────────────────────────────────

    [Fact]
    public void MoveToFirst_SetsCursorToZero()
    {
        var (ctrl, state) = MakePanel(10);
        state.CursorIndex = 7;
        state.ScrollOffset = 5;

        ctrl.MoveToFirst(state);

        Assert.Equal(0, state.CursorIndex);
        Assert.Equal(0, state.ScrollOffset);
    }

    [Fact]
    public void MoveToLast_SetsCursorToLastItem()
    {
        var (ctrl, state) = MakePanel(10);
        ctrl.MoveToLast(state, 5);
        Assert.Equal(9, state.CursorIndex);
    }

    // ── Column navigation ────────────────────────────────────────────────────

    [Theory]
    [InlineData(30, 1, 0, +1, 5, 6, 0)]
    [InlineData(30, 7, 0, +1, 5, 12, 5)]
    [InlineData(30, 7, 0, -1, 5, 2, 0)]
    [InlineData(30, 8, 6, -1, 5, 3, 1)]
    [InlineData(30, 9, 2, +1, 5, 14, 7)]
    [InlineData(30, 3, 0, -1, 5, 0, 0)]
    [InlineData(8, 4, 0, +1, 5, 7, 0)]
    [InlineData(23, 17, 10, +1, 5, 22, 13)]
    [InlineData(23, 22, 13, +1, 5, 22, 13)]
    [InlineData(30, 9, 3, +1, 4, 13, 7)]
    [InlineData(30, 5, 3, -1, 4, 1, 0)]
    public void MoveCursorByColumn_MovesByColumnHeightAndScrollsWhenNeeded(
        int itemCount, int cursor, int offset, int direction, int rowsPerColumn,
        int expectedCursor, int expectedOffset)
    {
        var (ctrl, state) = MakePanel(itemCount);
        state.CursorIndex = cursor;
        state.ScrollOffset = offset;

        ctrl.MoveCursorByColumn(state, direction, rowsPerColumn, columnCount: 2,
            visibleRows: rowsPerColumn * 2);

        Assert.Equal(expectedCursor, state.CursorIndex);
        Assert.Equal(expectedOffset, state.ScrollOffset);
        Assert.InRange(state.CursorIndex, state.ScrollOffset, state.ScrollOffset + rowsPerColumn * 2 - 1);
    }

    [Fact]
    public void MoveCursorByColumn_RepeatedMovesPreserveVisualRow()
    {
        var (ctrl, state) = MakePanel(40);
        state.CursorIndex = 2;

        foreach (int expected in new[] { 7, 12, 17, 22, 27 })
        {
            ctrl.MoveCursorByColumn(state, +1, rowsPerColumn: 5, columnCount: 2, visibleRows: 10);
            Assert.Equal(expected, state.CursorIndex);
            Assert.Equal(2, (state.CursorIndex - state.ScrollOffset) % 5);
        }

        foreach (int expected in new[] { 22, 17, 12, 7, 2 })
        {
            ctrl.MoveCursorByColumn(state, -1, rowsPerColumn: 5, columnCount: 2, visibleRows: 10);
            Assert.Equal(expected, state.CursorIndex);
            Assert.Equal(2, (state.CursorIndex - state.ScrollOffset) % 5);
        }

        Assert.Equal(0, state.ScrollOffset);
    }

    [Fact]
    public void MoveCursorByColumn_UsesNewColumnHeightAfterResize()
    {
        var (ctrl, state) = MakePanel(40);
        state.CursorIndex = 2;

        ctrl.MoveCursorByColumn(state, +1, rowsPerColumn: 5, columnCount: 2, visibleRows: 10);
        Assert.Equal(7, state.CursorIndex);

        ctrl.MoveCursorByColumn(state, +1, rowsPerColumn: 4, columnCount: 2, visibleRows: 8);
        Assert.Equal(11, state.CursorIndex);
        Assert.Equal(4, state.ScrollOffset);
    }

    [Fact]
    public void MoveCursorByColumn_EmptyPanelDoesNotMove()
    {
        var (ctrl, state) = MakePanel(0);

        ctrl.MoveCursorByColumn(state, +1, rowsPerColumn: 5, columnCount: 2, visibleRows: 10);
        ctrl.MoveCursorByColumn(state, -1, rowsPerColumn: 5, columnCount: 2, visibleRows: 10);

        Assert.Equal(0, state.CursorIndex);
        Assert.Equal(0, state.ScrollOffset);
    }

    [Fact]
    public void MoveCursorByColumn_SingleColumn_UsesFirstAndLastItems()
    {
        var (ctrl, state) = MakePanel(8);
        state.CursorIndex = 4;

        ctrl.MoveCursorByColumn(state, direction: -1, rowsPerColumn: 5, columnCount: 1, visibleRows: 5);
        Assert.Equal(0, state.CursorIndex);

        ctrl.MoveCursorByColumn(state, direction: +1, rowsPerColumn: 5, columnCount: 1, visibleRows: 5);
        Assert.Equal(7, state.CursorIndex);
    }

    // ── Page navigation ───────────────────────────────────────────────────────

    [Fact]
    public void MoveCursor_PageDown_MovesFullPage()
    {
        var (ctrl, state) = MakePanel(20);
        ctrl.MoveCursor(state, +5, 5); // page size = 5
        Assert.Equal(5, state.CursorIndex);
    }

    [Fact]
    public void MoveCursor_PageUp_MovesFullPage()
    {
        var (ctrl, state) = MakePanel(20);
        state.CursorIndex = 10;
        state.ScrollOffset = 6;

        ctrl.MoveCursor(state, -5, 5);

        Assert.Equal(5, state.CursorIndex);
    }

    // ── CurrentItem ───────────────────────────────────────────────────────────

    [Fact]
    public void CurrentItem_ReturnsItemUnderCursor()
    {
        var (ctrl, state) = MakePanel(5);
        state.CursorIndex = 2;

        var item = ctrl.CurrentItem(state);

        Assert.NotNull(item);
        Assert.Equal("file02.txt", item.Name);
    }

    [Fact]
    public void CurrentItem_ReturnsNullForEmptyList()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(Root);
        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs));
        var state = new FilePanelState { CurrentDirectory = Root };
        ctrl.LoadDirectory(state, Root);

        Assert.Null(ctrl.CurrentItem(state));
    }

    [Fact]
    public void TryFindFirstQuickSearchMatch_ReturnsFirstPrefixMatchInPanelOrder()
    {
        var state = new FilePanelState { CurrentDirectory = Root };
        state.Items.Add(new FilePanelItem { Name = "beta.txt", FullPath = Root + @"\beta.txt", IsDirectory = false });
        state.Items.Add(new FilePanelItem { Name = "Gamma", FullPath = Root + @"\Gamma", IsDirectory = true });
        state.Items.Add(new FilePanelItem { Name = "gemini.md", FullPath = Root + @"\gemini.md", IsDirectory = false });

        Assert.True(PanelController.TryFindFirstQuickSearchMatch(state, "g", out int itemIndex));
        Assert.Equal(1, itemIndex);
    }

    [Fact]
    public void TryFindFirstQuickSearchMatch_IsCaseInsensitive()
    {
        var state = new FilePanelState { CurrentDirectory = Root };
        state.Items.Add(new FilePanelItem { Name = "GEMINI.md", FullPath = Root + @"\GEMINI.md", IsDirectory = false });

        Assert.True(PanelController.TryFindFirstQuickSearchMatch(state, "gem", out int itemIndex));
        Assert.Equal(0, itemIndex);
    }

    [Fact]
    public void TryFindFirstQuickSearchMatch_SkipsParentDirectoryItem()
    {
        var state = new FilePanelState { CurrentDirectory = Root };
        state.Items.Add(new FilePanelItem { Name = "..", FullPath = @"C:\", IsDirectory = true, IsParentDirectory = true });
        state.Items.Add(new FilePanelItem { Name = "..data", FullPath = Root + @"\..data", IsDirectory = true });

        Assert.True(PanelController.TryFindFirstQuickSearchMatch(state, "..", out int itemIndex));
        Assert.Equal(1, itemIndex);
    }

    [Fact]
    public void TryFindFirstQuickSearchMatch_ReturnsFalseWhenPrefixDoesNotMatch()
    {
        var state = new FilePanelState { CurrentDirectory = Root };
        state.Items.Add(new FilePanelItem { Name = "alpha.txt", FullPath = Root + @"\alpha.txt", IsDirectory = false });

        Assert.False(PanelController.TryFindFirstQuickSearchMatch(state, "z", out int itemIndex));
        Assert.Equal(-1, itemIndex);
    }

    [Fact]
    public void SetSortMode_WhenCurrentItemStillExists_KeepsCursorOnSameItem()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(Root,
            new FilePanelItem { Name = "a.txt", FullPath = Root + @"\a.txt", IsDirectory = false, Size = 30 },
            new FilePanelItem { Name = "b.txt", FullPath = Root + @"\b.txt", IsDirectory = false, Size = 10 },
            new FilePanelItem { Name = "c.txt", FullPath = Root + @"\c.txt", IsDirectory = false, Size = 20 });
        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs));
        var state = new FilePanelState { CurrentDirectory = Root };
        ctrl.LoadDirectory(state, Root);
        state.CursorIndex = 1;

        ctrl.SetSortMode(state, SortMode.Size, visibleRows: 10);

        Assert.Equal("b.txt", ctrl.CurrentItem(state)?.Name);
    }

    [Fact]
    public void SetSortMode_WhenCursorIndexBecomesOutOfRange_ClampsCursor()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(Root, FileItem("a.txt"), FileItem("b.txt"), FileItem("c.txt"));
        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs));
        var state = new FilePanelState { CurrentDirectory = Root };
        ctrl.LoadDirectory(state, Root);
        state.CursorIndex = 2;

        fs.AddDirectory(Root, FileItem("a.txt"), FileItem("b.txt"));

        ctrl.SetSortMode(state, SortMode.Size, visibleRows: 10);

        Assert.InRange(state.CursorIndex, 0, state.Items.Count - 1);
    }

    // ── GoToParent ────────────────────────────────────────────────────────────

    [Fact]
    public void WindowsGoToParent_NavigatesToParentDirectory()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(Sub1);
        fs.AddDirectory(Root,
            new FilePanelItem { Name = "Sub1", FullPath = Sub1, IsDirectory = true });

        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs), new WindowsPanelPathSemantics());
        var state = new FilePanelState { CurrentDirectory = Sub1 };
        ctrl.LoadDirectory(state, Sub1);

        ctrl.GoToParent(state, visibleRows: 10);

        Assert.Equal(Root, state.CurrentDirectory);
    }

    [Fact]
    public void WindowsGoToParent_PositionsCursorOnChildDirectory()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(Sub1);
        fs.AddDirectory(Root,
            new FilePanelItem { Name = "OtherDir", FullPath = @"C:\Root\OtherDir", IsDirectory = true },
            new FilePanelItem { Name = "Sub1", FullPath = Sub1, IsDirectory = true },
            new FilePanelItem { Name = "ZDir", FullPath = @"C:\Root\ZDir", IsDirectory = true });

        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs), new WindowsPanelPathSemantics());
        var state = new FilePanelState { CurrentDirectory = Sub1 };
        ctrl.LoadDirectory(state, Sub1);

        ctrl.GoToParent(state, visibleRows: 10);

        Assert.Equal("Sub1", ctrl.CurrentItem(state)?.Name);
    }

    [Fact]
    public void WindowsGoToParent_ScrollsToChildDirectoryWhenItIsBelowVisibleRows()
    {
        var fs = new FakeFileSystemService();
        var childPath = @"C:\Root\Sub25";
        fs.AddDirectory(childPath);

        var rootItems = Enumerable.Range(0, 25)
            .Select(i => new FilePanelItem
            {
                Name = $"Dir{i:D2}",
                FullPath = $@"C:\Root\Dir{i:D2}",
                IsDirectory = true,
            })
            .Append(new FilePanelItem
            {
                Name = "Sub25",
                FullPath = childPath,
                IsDirectory = true,
            })
            .ToArray();

        fs.AddDirectory(Root, rootItems);

        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs), new WindowsPanelPathSemantics());
        var state = new FilePanelState { CurrentDirectory = childPath };
        ctrl.LoadDirectory(state, childPath);

        ctrl.GoToParent(state, visibleRows: 5);

        Assert.Equal("Sub25", ctrl.CurrentItem(state)?.Name);
        Assert.True(state.ScrollOffset <= state.CursorIndex);
        Assert.True(state.CursorIndex < state.ScrollOffset + 5);
    }

    [Fact]
    public void WindowsGoToParent_FromDirectoryBelowDriveRoot_NavigatesToDriveRoot()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(Root);
        fs.AddDirectory(@"C:\",
            new FilePanelItem { Name = "Root", FullPath = Root, IsDirectory = true });

        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs), new WindowsPanelPathSemantics());
        var state = new FilePanelState { CurrentDirectory = Root };
        ctrl.LoadDirectory(state, Root);

        ctrl.GoToParent(state, visibleRows: 10);

        Assert.Equal(@"C:\", state.CurrentDirectory);
        Assert.Equal("Root", ctrl.CurrentItem(state)?.Name);
    }

    [Fact]
    public void WindowsGoToParent_FromDriveRoot_DoesNothing()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory(@"C:\",
            new FilePanelItem { Name = "Root", FullPath = Root, IsDirectory = true });

        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs), new WindowsPanelPathSemantics());
        var state = new FilePanelState { CurrentDirectory = @"C:\" };
        ctrl.LoadDirectory(state, @"C:\");

        ctrl.GoToParent(state, visibleRows: 10);

        Assert.Equal(@"C:\", state.CurrentDirectory);
        Assert.Equal("Root", ctrl.CurrentItem(state)?.Name);
    }

    [Fact]
    public void UnixGoToParent_FromUnixPath_NavigatesToParentDirectory()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory("/home/user/project");
        fs.AddDirectory("/home/user",
            new FilePanelItem { Name = "project", FullPath = "/home/user/project", IsDirectory = true });

        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs), new UnixPanelPathSemantics());
        var state = new FilePanelState { CurrentDirectory = "/home/user/project" };
        ctrl.LoadDirectory(state, "/home/user/project");

        ctrl.GoToParent(state, visibleRows: 10);

        Assert.Equal("/home/user", state.CurrentDirectory);
    }

    [Fact]
    public void UnixGoToParent_FromUnixPath_PositionsCursorOnChildDirectory()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory("/home/user");
        fs.AddDirectory("/home",
            new FilePanelItem { Name = "other", FullPath = "/home/other", IsDirectory = true },
            new FilePanelItem { Name = "user", FullPath = "/home/user", IsDirectory = true });

        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs), new UnixPanelPathSemantics());
        var state = new FilePanelState { CurrentDirectory = "/home/user" };
        ctrl.LoadDirectory(state, "/home/user");

        ctrl.GoToParent(state, visibleRows: 10);

        Assert.Equal("/home", state.CurrentDirectory);
        Assert.Equal("user", ctrl.CurrentItem(state)?.Name);
    }

    [Fact]
    public void UnixGoToParent_FromDirectoryBelowRoot_NavigatesToRoot()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory("/home");
        fs.AddDirectory("/",
            new FilePanelItem { Name = "home", FullPath = "/home", IsDirectory = true });

        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs), new UnixPanelPathSemantics());
        var state = new FilePanelState { CurrentDirectory = "/home" };
        ctrl.LoadDirectory(state, "/home");

        ctrl.GoToParent(state, visibleRows: 10);

        Assert.Equal("/", state.CurrentDirectory);
        Assert.Equal("home", ctrl.CurrentItem(state)?.Name);
    }

    [Fact]
    public void UnixGoToParent_FromUnixRoot_DoesNothing()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory("/",
            new FilePanelItem { Name = "home", FullPath = "/home", IsDirectory = true });

        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs), new UnixPanelPathSemantics());
        var state = new FilePanelState { CurrentDirectory = "/" };
        ctrl.LoadDirectory(state, "/");

        ctrl.GoToParent(state, visibleRows: 10);

        Assert.Equal("/", state.CurrentDirectory);
        Assert.Equal("home", ctrl.CurrentItem(state)?.Name);
    }

    [Fact]
    public void TryGoToParent_UsesConfiguredPathSemantics()
    {
        var fs = new FakeFileSystemService();
        fs.AddDirectory("/home/user");
        fs.AddDirectory("/home",
            new FilePanelItem { Name = "user", FullPath = "/home/user", IsDirectory = true });

        var ctrl = TestPanelControllerFactory.Create(new FakePanelViewBuilder(fs), new UnixPanelPathSemantics());
        var state = new FilePanelState { CurrentDirectory = "/home/user" };
        ctrl.LoadDirectory(state, "/home/user");

        bool navigated = ctrl.TryGoToParent(state, visibleRows: 10);

        Assert.True(navigated);
        Assert.Equal("/home", state.CurrentDirectory);
        Assert.Equal("user", ctrl.CurrentItem(state)?.Name);
    }

    private sealed class ThrowingFileSystemService : IFileSystemService
    {
        public IReadOnlyList<FilePanelItem> ReadDirectory(string path) =>
            throw new IOException("Cannot read directory.");

        public bool DirectoryExists(string path) => false;
        public bool FileExists(string path) => false;
    }
}
