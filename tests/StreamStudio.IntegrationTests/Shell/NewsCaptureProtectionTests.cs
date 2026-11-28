using StreamStudio.App.Shell;

namespace StreamStudio.IntegrationTests.Shell;

public sealed class NewsCaptureProtectionTests
{
    [Fact]
    public void DocumentReplacementRetiresOnlyAcquisitionsFromThePreviousDocument()
    {
        var protectCalls = 0;
        var restoreCalls = 0;
        var protection = CreateProtection(
            () => { protectCalls++; return true; },
            () => restoreCalls++);

        var abandoned = protection.Acquire()!;
        protection.NavigationStarting(17);
        var currentDocumentLease = protection.Acquire()!;
        protection.NavigationStarting(17);

        protection.SourceChanged(isNewDocument: true);
        protection.NavigationCompleted(17, isSuccess: true);
        abandoned.Dispose();

        Assert.Equal(1, protectCalls);
        Assert.Equal(0, restoreCalls);

        currentDocumentLease.Dispose();

        Assert.Equal(1, restoreCalls);
    }

    [Fact]
    public void FailedProtectionDoesNotCreateAnAcquisition()
    {
        var restoreCalls = 0;
        var protection = CreateProtection(() => false, () => restoreCalls++);

        Assert.Null(protection.Acquire());

        Assert.Equal(0, restoreCalls);
    }

    [Fact]
    public void SameDocumentNavigationKeepsTheVisibleScriptProtected()
    {
        var restoreCalls = 0;
        var protection = CreateProtection(() => true, () => restoreCalls++);

        var lease = protection.Acquire()!;
        protection.NavigationStarting(23);
        protection.SourceChanged(isNewDocument: false);
        protection.NavigationCompleted(23, isSuccess: true);

        Assert.Equal(0, restoreCalls);

        lease.Dispose();

        Assert.Equal(1, restoreCalls);
    }

    [Fact]
    public void FailedNavigationDoesNotRetireTheOldDocumentLease()
    {
        var restoreCalls = 0;
        var protection = CreateProtection(() => true, () => restoreCalls++);

        var lease = protection.Acquire()!;
        protection.NavigationStarting(31);
        protection.SourceChanged(isNewDocument: true);
        protection.NavigationCompleted(31, isSuccess: false);

        Assert.Equal(0, restoreCalls);

        lease.Dispose();

        Assert.Equal(1, restoreCalls);
    }

    [Fact]
    public void TrackerOperationsAndLeaseRestoreRunOnTheDispatcher()
    {
        var onDispatcher = false;
        var dispatcherCalls = 0;
        var callbacksOnDispatcher = true;
        var protection = new NewsCaptureProtection(
            () =>
            {
                callbacksOnDispatcher &= onDispatcher;
                return true;
            },
            () => callbacksOnDispatcher &= onDispatcher,
            operation =>
            {
                dispatcherCalls++;
                onDispatcher = true;
                try { operation(); }
                finally { onDispatcher = false; }
            });

        var lease = protection.Acquire()!;
        protection.NavigationStarting(29);
        protection.SourceChanged(isNewDocument: true);
        protection.NavigationCompleted(29, isSuccess: true);
        lease.Dispose();

        Assert.True(callbacksOnDispatcher);
        Assert.Equal(5, dispatcherCalls);
    }

    private static NewsCaptureProtection CreateProtection(Func<bool> protect, Action restore) =>
        new(protect, restore, operation => operation());
}
