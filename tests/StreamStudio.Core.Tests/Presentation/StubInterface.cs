using System.Reflection;

namespace StreamStudio.Core.Tests.Presentation;

/// <summary>
/// A stand-in for a big interface when a test uses only a few members: properties hold what the test sets, events are
/// raised on demand, tasks finish at once, and <see cref="On"/> replaces any method.
/// </summary>
public class StubInterface : DispatchProxy
{
    private readonly Dictionary<string, object?> _values = [];
    private readonly Dictionary<string, Delegate?> _handlers = [];
    private readonly Dictionary<string, Func<object?[], object?>> _methods = [];

    public static T Create<T>() where T : class => Create<T, StubInterface>();

    public static StubInterface Of<T>(T stub) where T : class => (StubInterface)(object)stub;

    public StubInterface Set(string property, object? value)
    {
        _values[property] = value;
        return this;
    }

    public StubInterface On(string method, Func<object?[], object?> run)
    {
        _methods[method] = run;
        return this;
    }

    public void Raise(string eventName, object? sender = null, object? args = null)
    {
        if (_handlers.GetValueOrDefault(eventName) is { } handler)
        {
            handler.DynamicInvoke(sender ?? this, args ?? EventArgs.Empty);
        }
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var name = targetMethod!.Name;
        args ??= [];
        if (name.StartsWith("get_", StringComparison.Ordinal))
        {
            return _values.TryGetValue(name[4..], out var value) ? value : Default(targetMethod.ReturnType);
        }

        if (name.StartsWith("add_", StringComparison.Ordinal))
        {
            var key = name[4..];
            _handlers[key] = Delegate.Combine(_handlers.GetValueOrDefault(key), (Delegate?)args[0]);
            return null;
        }

        if (name.StartsWith("remove_", StringComparison.Ordinal))
        {
            var key = name[7..];
            _handlers[key] = Delegate.Remove(_handlers.GetValueOrDefault(key), (Delegate?)args[0]);
            return null;
        }

        if (_methods.TryGetValue(name, out var method))
        {
            return method(args);
        }

        return Default(targetMethod.ReturnType);
    }

    private static object? Default(Type type)
    {
        if (type == typeof(Task)) return Task.CompletedTask;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var inner = type.GetGenericArguments()[0];
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(inner).Invoke(null, [Default(inner)]);
        }

        return type.IsValueType ? Activator.CreateInstance(type) : null;
    }
}
