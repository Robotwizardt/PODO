using PaperTodo;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace WitchDrawer.App.Tests;

[Collection(WpfWindowTestCollection.Name)]
public sealed class ProjectAttachmentPaperPresentationTests
{
    [Fact]
    public void TrySetProjectAttachmentPresentation_ExpandsCollapsedTodoPaperWindow()
    {
        RunOnSta(() =>
        {
            using var workspace = new TempDirectory();
            var previousController = AppController.Current;
            PaperWindow? window = null;
            try
            {
                using var controller = new AppController(
                    workspace.Path,
                    enableStandaloneTray: false,
                    ownsApplicationLifetime: false);

                controller.State.UseCapsuleMode = true;
                controller.State.UseDeepCapsuleMode = false;
                controller.State.EnableAnimations = false;

                var paper = new PaperData
                {
                    Type = PaperTypes.Todo,
                    Title = "海诚待办",
                    Items =
                    [
                        new PaperItem { Text = "项1" },
                        new PaperItem { Text = "项2" }
                    ],
                    Width = 300,
                    Height = 320,
                    X = 80,
                    Y = 80,
                    IsVisible = true,
                    IsCollapsed = false
                };
                controller.State.Papers.Add(paper);
                controller.ShowPaper(paper, activate: false);

                window = GetWindow(controller, paper.Id);
                window.SetCollapsedState(collapsed: true, animate: false, saveGeometry: false);

                var shell = GetShell(window);
                var capsuleShell = GetCapsuleShell(window);
                Assert.True(paper.IsCollapsed);
                Assert.Equal(Visibility.Collapsed, shell.Visibility);
                Assert.Equal(Visibility.Visible, capsuleShell.Visibility);
                Assert.Equal(ResizeMode.NoResize, window.ResizeMode);

                var applied = controller.TrySetProjectAttachmentPresentation(
                    paper.Id,
                    new Rect(120, 140, 320, 360),
                    isVisible: true);

                Assert.True(applied);
                Assert.False(paper.IsCollapsed);
                Assert.True(window.HasExpandedPaperSurface);
                Assert.Equal(Visibility.Visible, shell.Visibility);
                Assert.Equal(1.0, shell.Opacity);
                Assert.Equal(Visibility.Collapsed, capsuleShell.Visibility);
                Assert.Equal(ResizeMode.CanResizeWithGrip, window.ResizeMode);
                Assert.Equal(120, window.Left);
                Assert.Equal(140, window.Top);
                Assert.Equal(320, window.Width);
                Assert.Equal(360, window.Height);
            }
            finally
            {
                if (window is { IsClosed: false })
                {
                    window.Close();
                }
                SealPaperWindowTemplates();
                typeof(AppController).GetProperty(nameof(AppController.Current))!
                    .SetValue(null, previousController);
            }
        });
    }

    [Fact]
    public void TrySetProjectAttachmentPresentation_ReconcilesDesyncedCollapsedVisualState()
    {
        RunOnSta(() =>
        {
            using var workspace = new TempDirectory();
            var previousController = AppController.Current;
            PaperWindow? window = null;
            try
            {
                using var controller = new AppController(
                    workspace.Path,
                    enableStandaloneTray: false,
                    ownsApplicationLifetime: false);

                controller.State.UseCapsuleMode = true;
                controller.State.UseDeepCapsuleMode = false;
                controller.State.EnableAnimations = false;

                var paper = new PaperData
                {
                    Type = PaperTypes.Todo,
                    Title = "海诚待办",
                    Items =
                    [
                        new PaperItem { Text = "项1" },
                        new PaperItem { Text = "项2" }
                    ],
                    Width = 300,
                    Height = 320,
                    X = 80,
                    Y = 80,
                    IsVisible = true,
                    IsCollapsed = false
                };
                controller.State.Papers.Add(paper);
                controller.ShowPaper(paper, activate: false);

                window = GetWindow(controller, paper.Id);
                window.SetCollapsedState(collapsed: true, animate: false, saveGeometry: false);

                // 模拟旧 bug：模型被直接置回 false，但窗口视觉仍停留在胶囊态。
                paper.IsCollapsed = false;

                var shell = GetShell(window);
                var capsuleShell = GetCapsuleShell(window);
                Assert.Equal(Visibility.Collapsed, shell.Visibility);
                Assert.Equal(Visibility.Visible, capsuleShell.Visibility);
                Assert.Equal(ResizeMode.NoResize, window.ResizeMode);

                var applied = controller.TrySetProjectAttachmentPresentation(
                    paper.Id,
                    new Rect(160, 180, 340, 380),
                    isVisible: true);

                Assert.True(applied);
                Assert.False(paper.IsCollapsed);
                Assert.True(window.HasExpandedPaperSurface);
                Assert.Equal(Visibility.Visible, shell.Visibility);
                Assert.Equal(1.0, shell.Opacity);
                Assert.Equal(Visibility.Collapsed, capsuleShell.Visibility);
                Assert.Equal(ResizeMode.CanResizeWithGrip, window.ResizeMode);
                Assert.Equal(160, window.Left);
                Assert.Equal(180, window.Top);
                Assert.Equal(340, window.Width);
                Assert.Equal(380, window.Height);
            }
            finally
            {
                if (window is { IsClosed: false })
                {
                    window.Close();
                }
                SealPaperWindowTemplates();
                typeof(AppController).GetProperty(nameof(AppController.Current))!
                    .SetValue(null, previousController);
            }
        });
    }

    // Disposing the controller initializes PaperWindow's cached templates.
    // Seal them on their owning STA before other window tests reuse them.
    private static void SealPaperWindowTemplates()
    {
        foreach (var field in typeof(PaperWindow).GetFields(BindingFlags.Static | BindingFlags.NonPublic))
        {
            if (field.GetValue(null) is FrameworkTemplate { IsSealed: false } template && template.CheckAccess())
            {
                template.Seal();
            }

            if (field.GetValue(null) is Style { IsSealed: false } style && style.CheckAccess())
            {
                style.Seal();
            }
        }
    }

    private static PaperWindow GetWindow(AppController controller, string paperId)
    {
        var field = typeof(AppController).GetField(
            "_windows",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new Xunit.Sdk.XunitException("AppController._windows field was not found.");
        var windows = (Dictionary<string, PaperWindow>)field.GetValue(controller)!;
        return windows.TryGetValue(paperId, out var window)
            ? window
            : throw new Xunit.Sdk.XunitException($"No PaperWindow registered for paper '{paperId}'.");
    }

    private static Grid GetShell(PaperWindow window)
    {
        var field = typeof(PaperWindow).GetField(
            "_shell",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new Xunit.Sdk.XunitException("PaperWindow._shell field was not found.");
        return (Grid)field.GetValue(window)!;
    }

    private static Grid GetCapsuleShell(PaperWindow window)
    {
        var field = typeof(PaperWindow).GetField(
            "_capsuleShell",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new Xunit.Sdk.XunitException("PaperWindow._capsuleShell field was not found.");
        return (Grid)field.GetValue(window)!;
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "WitchDrawer.Tests",
                Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (System.IO.Directory.Exists(Path))
            {
                System.IO.Directory.Delete(Path, recursive: true);
            }
        }
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure != null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
