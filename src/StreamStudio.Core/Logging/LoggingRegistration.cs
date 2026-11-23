using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Logging;

public static class LoggingRegistration
{
    /// <summary>Adds the masked rolling file logger (logs\, 7 days) and the in-memory <see cref="ILogHistory"/>.</summary>
    public static ILoggingBuilder AddStreamStudioLogging(this ILoggingBuilder logging, AppPaths paths)
    {
        paths.EnsureCreated();
        logging.SetMinimumLevel(LogLevel.Debug);
        logging.Services.AddSingleton(paths);
        logging.Services.AddSingleton<ILogHistory>(new LogHistory(paths.LogsDir));
        logging.Services.AddSingleton<MaskedFileLoggerProvider>();
        logging.Services.AddSingleton<ILogFlushService>(sp => sp.GetRequiredService<MaskedFileLoggerProvider>());
        logging.Services.AddSingleton<ILogRetention>(sp => sp.GetRequiredService<MaskedFileLoggerProvider>());
        logging.Services.AddSingleton<ILoggerProvider>(sp => sp.GetRequiredService<MaskedFileLoggerProvider>());
        logging.Services.AddSingleton<IUserActionRunner, UserActionRunner>();
        logging.Services.AddSingleton<PreviousRunNotice>();
        return logging;
    }
}
