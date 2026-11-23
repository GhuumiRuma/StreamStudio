using StreamStudio.Core.Security;

namespace StreamStudio.Core.Tests.Security;

public sealed class SecretMaskerTests
{
    [Fact]
    public void The_profile_folder_is_shown_as_a_placeholder_in_either_slash_style()
    {
        var masker = new SecretMasker(@"C:\Users\madeupperson");

        var masked = masker.Mask(@"Missing C:\Users\MadeUpPerson\AppData\x.dll and C:/Users/madeupperson/y.dll");

        Assert.DoesNotContain("madeupperson", masked, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"%USERPROFILE%\AppData\x.dll", masked);
        Assert.Contains("%USERPROFILE%/y.dll", masked);
    }

    [Fact]
    public void MasksExactUrlEncodedSegmentsAndQueryValuesLongestFirst()
    {
        var masker = new SecretMasker();
        masker.Register("stream-123?expire=1700000000&sign=fakefakefake");
        masker.Register("stream-123");
        var text = "url=rtmp://x/live/stream-123?expire=1700000000&sign=fakefakefake encoded=stream-123%3Fexpire%3D1700000000%26sign%3Dfakefakefake path stream-123 query fakefakefake";
        var masked = masker.Mask(text);
        Assert.DoesNotContain("stream-123", masked);
        Assert.DoesNotContain("fakefakefake", masked);
        Assert.Contains("****", masked);
    }

    [Theory]
    [InlineData("pass=supersecret")]
    [InlineData("sign=abcdef012345")]
    [InlineData("token=tokentest")]
    [InlineData("key=keytest")]
    [InlineData("live_123456789_FAKEFAKEFAKE")]
    public void SafetyNetMasksLikelySecrets(string secretish)
    {
        var masked = new SecretMasker().Mask("value " + secretish);
        Assert.DoesNotContain(secretish, masked);
        Assert.Contains("****", masked);
    }

    [Fact]
    public void NullMasksToEmptyString() => Assert.Equal(string.Empty, new SecretMasker().Mask(null));

    [Fact]
    public void NewlyRegisteredSecretIsMaskedAfterFirstUse()
    {
        var masker = new SecretMasker();
        Assert.Equal("hello", masker.Mask("hello"));
        masker.Register("newsecretvalue");
        Assert.DoesNotContain("newsecretvalue", masker.Mask("newsecretvalue"));
    }

    [Fact]
    public async Task ParallelMaskingSmokeTest()
    {
        var masker = new SecretMasker();
        masker.Register("parallel-secret-value");
        await Parallel.ForAsync(0, 100, TestContext.Current.CancellationToken, (i, _) =>
        {
            Assert.DoesNotContain("parallel-secret-value", masker.Mask("x parallel-secret-value y"));
            return ValueTask.CompletedTask;
        });
    }
}
