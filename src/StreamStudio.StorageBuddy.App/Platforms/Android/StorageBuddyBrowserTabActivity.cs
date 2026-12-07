using Android.App;
using Android.Content;
using Microsoft.Identity.Client;

namespace StreamStudio.StorageBuddy.App;

[Activity(Exported = true)]
[IntentFilter(
    [Intent.ActionView],
    Categories = [Intent.CategoryBrowsable, Intent.CategoryDefault],
    DataScheme = "storagebuddy",
    DataHost = "auth")]
public class StorageBuddyBrowserTabActivity : BrowserTabActivity
{
}
