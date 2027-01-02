using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using Fumilume.Services;
using Fumilume.ViewModels;
using static Fumilume.Tests.MainWindowE2ETestHelper;

namespace Fumilume.Tests;

[Collection(HeadlessAppCollection.Name)]
public sealed class EditorMouseTests(HeadlessAppFixture fixture)
{
    private const KeyModifiers Shift = KeyModifiers.Shift;
    private const KeyModifiers Alt = KeyModifiers.Alt;
    private const KeyModifiers None = KeyModifiers.None;

    private sealed record Gesture(string Kind, double X = 0, double Y = 0, KeyModifiers Keys = KeyModifiers.None, int Count = 1);

    private static Gesture Down(double x, double y, KeyModifiers keys = KeyModifiers.None, int count = 1)
        => new("down", x, y, keys, count);

    private static Gesture Move(double x, double y, KeyModifiers keys = KeyModifiers.None) => new("move", x, y, keys);

    private static Gesture Up(double x, double y, KeyModifiers keys = KeyModifiers.None) => new("up", x, y, keys);

    private static Gesture[] Click(double x, double y, KeyModifiers keys = KeyModifiers.None, int count = 1)
        => [Down(x, y, keys, count), Up(x, y, keys)];

    private static Gesture[] Drag(double x, double y, double toX, double toY, KeyModifiers keys = KeyModifiers.None, int count = 1)
        => [Down(x, y, keys, count), Move((x + toX) / 2, (y + toY) / 2, keys), Move(toX, toY, keys), Up(toX, toY, keys)];

    private static readonly Gesture[][] Operations =
    [
        Click(100, 100),
        Click(100, 100, count: 2),
        Click(100, 100, count: 3),
        [.. Click(60, 60), .. Click(200, 160, Shift)],
        [.. Click(60, 60, Alt), .. Click(200, 160, Alt | Shift)],
        Drag(60, 60, 200, 160),
        Drag(60, 60, 200, 160, Alt),
        Drag(100, 100, 100, 450),
        Drag(100, 100, 100, -40),
        Drag(100, 100, 750, 100),
        Drag(100, 100, 750, 450, Alt),
        Drag(100, 100, 220, 200, count: 2),
        Drag(100, 100, 220, 200, count: 3),
        [.. Drag(60, 60, 200, 160), .. Click(100, 100)],
        [.. Drag(60, 60, 200, 160), .. Click(300, 300, Shift)],
        [.. Drag(60, 60, 200, 160, Alt), .. Click(100, 100)],
        [.. Click(60, 60), new Gesture("scroll", Y: 60), .. Click(200, 160, Shift)],
        [Down(60, 60), new Gesture("scroll", Y: 60), Move(200, 160), Up(200, 160)],
        Click(100, 2),
        Click(100, 398),
        Click(100, 398, Alt),
        Click(698, 100),
        Click(100, 398, count: 2),
        Click(100, 2, count: 2),
        Click(100, 398, count: 3),
        [.. Click(100, 60), .. Click(100, 398, Shift)],
        Drag(100, 398, 200, 398),
        Drag(100, 398, 200, 300),
        Drag(100, 2, 200, 100),
        [new Gesture("margin", Y: 100), Up(-10, 100)],
        [new Gesture("margin", Y: 60), Move(-10, 160), Up(-10, 160)],
        [new Gesture("margin", Y: 398), Up(-10, 398)],
        [new Gesture("margin", Y: 100), Move(-10, 450), Up(-10, 450)],
    ];

    private static void Settle(Scope scope)
    {
        Dispatcher.UIThread.RunJobs();
        scope.Window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }

    private static (TextEditor Editor, ScrollViewer Viewer) Open(Scope scope)
    {
        var editor = scope.Window.FindControl<TextEditor>("Editor")!;
        editor.Width = 700;
        editor.Height = 400;
        editor.HorizontalAlignment = HorizontalAlignment.Left;
        editor.VerticalAlignment = VerticalAlignment.Top;
        var path = Path.Combine(scope.Path, "a.txt");
        File.WriteAllText(path, string.Join('\n', Enumerable.Range(1, 120)
            .Select(line => $"line {line} alpha beta " + new string('x', line % 5 * 40))));
        Pump(scope.Model.OpenPathsAsync([path]));
        Settle(scope);
        return (editor, editor.GetVisualDescendants().OfType<ScrollViewer>().First());
    }

    private static void Perform(Scope scope, TextEditor editor, ScrollViewer viewer, IEnumerable<Gesture> gestures)
    {
        var area = editor.TextArea;
        var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
        Avalonia.Input.InputElement pressed = area;
        foreach (var gesture in gestures)
        {
            var point = area.TextView.TranslatePoint(new Point(gesture.X, gesture.Y), scope.Window)!.Value;
            var held = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
            switch (gesture.Kind)
            {
                case "down":
                    pressed = area;
                    area.TextView.RaiseEvent(new PointerPressedEventArgs(
                        area.TextView, pointer, scope.Window, point, 0, held, gesture.Keys, gesture.Count));
                    break;
                case "margin":
                    var margin = area.LeftMargins[0];
                    point = margin.TranslatePoint(new Point(margin.Bounds.Width / 2, gesture.Y), scope.Window)!.Value;
                    pressed = margin;
                    margin.RaiseEvent(new PointerPressedEventArgs(margin, pointer, scope.Window, point, 0, held, gesture.Keys, 1));
                    break;
                case "move":
                    pressed.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, pressed, pointer, scope.Window, point, 0,
                        new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), gesture.Keys));
                    break;
                case "up":
                    pressed.RaiseEvent(new PointerReleasedEventArgs(pressed, pointer, scope.Window, point, 0,
                        new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                        gesture.Keys, MouseButton.Left));
                    break;
                default:
                    viewer.Offset += new Vector(0, gesture.Y);
                    break;
            }
        }
    }

    private static string Run(Scope scope, TextEditor editor, ScrollViewer viewer, double top, IEnumerable<Gesture> gestures)
    {
        editor.TextArea.ClearSelection();
        editor.CaretOffset = 0;
        Settle(scope);
        viewer.Offset = new Vector(0, top);
        Settle(scope);
        Perform(scope, editor, viewer, gestures);
        Settle(scope);
        var selection = editor.TextArea.Selection;
        var offset = editor.TextArea.TextView.ScrollOffset;
        return FormattableString.Invariant(
            $"{editor.CaretOffset},{editor.SelectionStart},{editor.SelectionLength},{(selection is RectangleSelection ? 'r' : 's')},{offset.X:0},{offset.Y:0}");
    }

    [Fact]
    public void MouseGesturesBehaveAsBefore() => fixture.Run(() =>
    {
        Assert.SkipWhen(HeadlessAppFixture.UsesSkia, "固定値は描画を省いた文字幅で採ったもの");
        using var scope = new Scope();
        var (editor, viewer) = Open(scope);
        var actual = new List<string>();
        foreach (var top in new[] { 0.0, 1008, 100_000 })
        {
            actual.AddRange(Operations.Select(operation => Run(scope, editor, viewer, top, operation)));
        }

        Assert.Equal(Expected, actual);
    });

    [Theory]
    [InlineData(100, 398, false)]
    [InlineData(698, 100, true)]
    public void AShakyClickOnACutOffLineSelectsNothing(double x, double y, bool alt) => fixture.Run(() =>
    {
        using var scope = new Scope();
        var (editor, viewer) = Open(scope);
        var keys = alt ? Alt : None;

        var result = Run(scope, editor, viewer, 1008, [Down(x, y, keys), Move(x + 1, y, keys), Up(x + 1, y, keys)]);

        Assert.Equal("0", result.Split(',')[2]);
    });

    private static readonly string[] Expected =
    [
        "508,508,0,s,0,0", "512,508,4,s,0,0", "553,495,58,s,0,0", "990,305,685,s,0,0",
        "990,305,685,r,0,0", "990,305,685,s,0,0", "990,305,685,r,0,0", "2064,508,1556,s,0,12",
        "13,13,495,s,0,0", "553,508,45,s,0,0", "2150,508,1642,r,129,12", "1150,508,642,s,121,0",
        "1150,495,655,s,121,0", "508,508,0,s,0,0", "1691,305,1386,s,0,0", "508,508,0,s,0,0",
        "1178,305,873,s,0,60", "1178,305,873,s,0,60", "13,13,0,s,0,0", "2064,2064,0,s,0,12",
        "2064,2064,0,r,0,12", "553,553,0,s,0,0", "2064,2059,5,s,0,12", "17,13,4,s,0,0",
        "2150,2051,99,s,121,12", "2064,310,1754,s,0,12", "2178,2064,114,s,0,30", "1678,1678,386,s,0,0",
        "522,13,509,s,0,0", "554,495,59,s,0,0", "991,297,694,s,0,0", "2151,2051,100,s,0,25",
        "2151,495,1656,s,0,25",
        "6304,6304,0,s,0,1008", "6304,6299,5,s,0,1008", "6470,6291,179,s,719,1008", "6678,6059,619,s,0,1008",
        "6678,6059,619,r,0,1008", "6678,6059,619,s,0,1008", "6678,6059,619,r,0,1008", "7984,6304,1680,s,0,1022",
        "5664,5664,640,s,0,988", "6391,6304,87,s,129,1008", "7990,6304,1686,r,129,1022", "6990,6299,691,s,0,1008",
        "6990,6291,699,s,0,1008", "6304,6304,0,s,0,1008", "7531,6059,1472,s,0,1008", "6304,6304,0,s,0,1008",
        "7018,6059,959,s,0,1068", "7018,6059,959,s,0,1068", "5664,5664,0,s,0,988", "7984,7984,0,s,0,1022",
        "7984,7984,0,r,0,1022", "6384,6384,0,s,76,1008", "7984,7979,5,s,0,1022", "5664,5659,5,s,0,988",
        "7990,7971,19,s,0,1022", "7984,6064,1920,s,0,1022", "8018,7984,34,s,0,1040", "7518,7518,466,s,0,1008",
        "6318,5664,654,s,0,1008", "6471,6291,180,s,0,1008", "6791,6051,740,s,0,1008", "7991,7971,20,s,0,1035",
        "7991,6291,1700,s,0,1035",
        "12004,12004,0,s,0,2068", "12004,12004,0,s,0,2073", "12004,12004,0,s,0,2073", "12011,11999,12,s,0,2068",
        "12011,11999,12,r,0,2068", "12011,11999,12,s,0,2068", "12011,11999,12,r,0,2068", "12004,12004,0,s,0,2068",
        "12004,12004,0,s,0,2068", "12011,12004,7,s,0,2068", "12011,12004,7,r,129,2068", "12004,12004,0,s,0,2073",
        "12004,12004,0,s,0,2073", "12004,12004,0,s,0,2068", "12011,11999,12,s,0,2068", "12004,12004,0,s,0,2068",
        "12011,11999,12,s,0,2068", "12011,11999,12,s,0,2068", "12004,12004,0,s,0,2068", "12004,12004,0,s,0,2068",
        "12004,12004,0,r,0,2068", "12011,12011,0,s,0,2068", "12004,12004,0,s,0,2073", "12005,12000,5,s,0,2068",
        "12004,12004,0,s,0,2073", "12004,12004,0,s,0,2068", "12011,12004,7,s,0,2068", "12011,12004,7,s,0,2068",
        "12011,12004,7,s,0,2068", "0,0,0,s,0,2073", "0,0,0,s,0,2073", "0,0,0,s,0,2073",
        "0,0,0,s,0,2073",
    ];
}
