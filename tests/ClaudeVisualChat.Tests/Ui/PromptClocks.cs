using ClaudeVisualChat.Controls;

namespace ClaudeVisualChat.Tests.Ui;

// the clocks of the request card's pause, for the tests of the permission card and of the question card

/// <summary>A clock that moves only when the test says.</summary>
internal sealed class ManualClock : IPromptClock
{
    public System.TimeSpan Now { get; private set; } = System.TimeSpan.FromHours(1);

    public void Advance(int milliseconds) => Now += System.TimeSpan.FromMilliseconds(milliseconds);
}

/// <summary>
/// A clock where a second goes by between any two readings, so no answer ever comes too soon: for the tests that
/// are not about the pause after a new request.
/// </summary>
internal sealed class SlowClock : IPromptClock
{
    private System.TimeSpan _now = System.TimeSpan.FromHours(1);

    public System.TimeSpan Now => _now += System.TimeSpan.FromSeconds(1);
}
