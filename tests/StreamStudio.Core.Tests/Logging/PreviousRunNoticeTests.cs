using StreamStudio.Core.Logging;

namespace StreamStudio.Core.Tests.Logging;

public sealed class PreviousRunNoticeTests
{
    [Fact]
    public void Says_it_changed_only_when_the_notice_comes_or_goes()
    {
        var notice = new PreviousRunNotice();
        var seen = new List<bool>();
        notice.Changed += (sender, _) =>
        {
            Assert.Same(notice, sender);
            seen.Add(notice.Pending);
        };

        notice.Set(false);
        notice.Set(true);
        notice.Set(true);
        notice.Dismiss();
        notice.Dismiss();

        Assert.Equal([true, false], seen);
    }

    [Fact]
    public void A_listener_that_throws_reaches_the_caller_after_the_notice_changed()
    {
        var notice = new PreviousRunNotice();
        notice.Changed += (_, _) => throw new InvalidOperationException("The page broke.");

        Assert.Throws<InvalidOperationException>(() => notice.Set(true));

        Assert.True(notice.Pending);
    }
}
