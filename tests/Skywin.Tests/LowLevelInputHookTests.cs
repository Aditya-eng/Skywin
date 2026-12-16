using Skywin.Safety;

namespace Skywin.Tests;

/// <summary>
/// Installs real system hooks and injects the harmless F24 key. Needs an interactive
/// desktop session; filter out with <c>--filter "Category!=Desktop"</c> on CI.
/// </summary>
[Trait("Category", "Desktop")]
[Collection("Desktop")]
public sealed class LowLevelInputHookTests(TestWindowFixture fixture)
{
    [Fact]
    public async Task Sees_injected_keys_and_tells_agent_tag_apart()
    {
        var previous = Skywin.Actuation.InputInjector.ForegroundRoot();
        await fixture.Window.TakeForegroundAsync();
        using var hook = new LowLevelInputHook();
        var seen = new List<InputEvent>();
        var gotBoth = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hook.InputReceived += e =>
        {
            if (e.VirtualKey != VirtualKeys.F24 || e.Kind != InputEventKind.KeyDown)
            {
                return;
            }

            lock (seen)
            {
                seen.Add(e);
                if (seen.Count == 2)
                {
                    gotBoth.TrySetResult();
                }
            }
        };
        hook.Start();

        SendKeyPress(VirtualKeys.F24, InputSignature.AgentTag);
        SendKeyPress(VirtualKeys.F24, 0);
        await gotBoth.Task.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.All(seen, e => Assert.True(e.IsInjected));
        Assert.True(seen[0].FromAgent);
        Assert.False(seen[1].FromAgent);
        await Skywin.Actuation.WindowControl.FocusAsync(previous, default);
    }

    [Theory]
    [InlineData(0x0201, 0u, InputEventKind.MouseButtonDown, MouseButton.Left)]
    [InlineData(0x0205, 0u, InputEventKind.MouseButtonUp, MouseButton.Right)]
    [InlineData(0x020B, 0x0002_0000u, InputEventKind.MouseButtonDown, MouseButton.X2)]
    [InlineData(0x020A, 0x0078_0000u, InputEventKind.MouseWheel, MouseButton.None)]
    [InlineData(0x0200, 0u, InputEventKind.MouseMove, MouseButton.None)]
    public void Classifies_mouse_messages(int msg, uint data, InputEventKind kind, MouseButton button) =>
        Assert.Equal((kind, button), LowLevelInputHook.ClassifyMouse(msg, data));

    [Fact]
    public unsafe void Input_struct_matches_win32_layout() =>
        Assert.Equal(nint.Size == 8 ? 40 : 28, sizeof(NativeMethods.INPUT));

    private static unsafe void SendKeyPress(int vk, nuint tag)
    {
        var inputs = stackalloc NativeMethods.INPUT[2];
        for (var i = 0; i < 2; i++)
        {
            inputs[i].type = NativeMethods.INPUT_KEYBOARD;
            inputs[i].u.ki = new NativeMethods.KEYBDINPUT
            {
                wVk = (ushort)vk,
                dwFlags = i == 1 ? NativeMethods.KEYEVENTF_KEYUP : 0,
                dwExtraInfo = tag,
            };
        }

        Assert.Equal(2u, NativeMethods.SendInput(2, inputs, sizeof(NativeMethods.INPUT)));
    }
}
