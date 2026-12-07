using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using AlgoTrader.Application.Abstractions;
using AlgoTrader.Application.Execution;
using AlgoTrader.Domain.Market;

namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>
/// Calls the documented Fubon Neo 2.5.0 futures surface. The gateway invokes this only after <see cref="FubonSdkCallGate"/> allows the configured environment.
/// </summary>
internal sealed class FubonSdkReflection : IFubonSdkTransport
{
    private readonly FubonNeoOptions _options;
    private readonly Lock _gate = new();
    private object? _sdk;
    private readonly List<object> _accounts = [];
    private readonly Dictionary<string, object> _orders = new(StringComparer.OrdinalIgnoreCase);

    public FubonSdkReflection(FubonNeoOptions options)
    {
        _options = options;
    }

    public event Action<FubonBrokerNotice>? Notice;

    public event Action<Tick>? Trade;

    public FubonSdkLoginOutcome Login(FubonLoginCredentials credentials)
    {
        var sdkType = FubonSdkLoader.ResolveSdkType(_options.SdkAssemblyPath);
        if (sdkType is null)
        {
            return new FubonSdkLoginOutcome(false, false, "Fubon SDK (FubonNeo) assembly not found. Install the 2.5.0 nupkg or set FubonNeo:SdkAssemblyPath.", []);
        }

        var (instance, constructError) = FubonSdkActivator.Create(sdkType, credentials.Environment, _options);
        if (instance is null)
        {
            return new FubonSdkLoginOutcome(true, false, constructError ?? "Could not create FubonSDK for the test socket.", []);
        }

        var methodName = credentials.Method == FubonLoginMethod.ApiKey ? "ApikeyLogin" : "Login";
        var secret = credentials.Method == FubonLoginMethod.ApiKey ? credentials.ApiKey : credentials.Password;
        var method = sdkType.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance);
        if (method is null)
        {
            return new FubonSdkLoginOutcome(true, false, $"Fubon SDK has no {methodName} method.", []);
        }

        try
        {
            var result = method.Invoke(instance, [credentials.Account, secret, credentials.CertificatePath, credentials.CertificatePassword]);
            if (result is null)
            {
                return new FubonSdkLoginOutcome(true, false, "Fubon SDK returned an empty login result.", []);
            }

            var success = ReadBool(result, "isSuccess", "IsSuccess");
            var message = ReadString(result, "message", "Message");
            var data = ReadObject(result, "data", "Data");
            if (!success)
            {
                return new FubonSdkLoginOutcome(true, false, message, ReadAccounts(data));
            }

            lock (_gate)
            {
                _sdk = instance;
                _accounts.Clear();
                _accounts.AddRange(Enumerate(data));
            }

            var extra = AttachSession(instance);
            var combined = string.IsNullOrWhiteSpace(extra) ? message : $"{message} {extra}".Trim();
            return new FubonSdkLoginOutcome(true, true, combined, ReadAccounts(data));
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            return new FubonSdkLoginOutcome(true, false, ex.InnerException.Message, []);
        }
        catch (Exception ex)
        {
            return new FubonSdkLoginOutcome(true, false, ex.Message, []);
        }
    }

    public void Logout()
    {
        object? sdk;
        lock (_gate)
        {
            sdk = _sdk;
            _sdk = null;
            _accounts.Clear();
            _orders.Clear();
        }

        if (sdk is null)
        {
            return;
        }

        var method = sdk.GetType().GetMethod("Logout", BindingFlags.Public | BindingFlags.Instance);
        method?.Invoke(sdk, null);
    }

    public FubonTradeOutcome PlaceOrder(FubonFuturesOrderSpec spec)
    {
        object? sdk;
        object? account;
        lock (_gate)
        {
            sdk = _sdk;
            account = FindAccount(spec.Account);
        }

        if (sdk is null)
        {
            return new FubonTradeOutcome(true, false, null, "Log in to the Fubon test environment before PlaceOrder.");
        }

        if (account is null)
        {
            return new FubonTradeOutcome(true, false, null, $"Login did not return futures account '{spec.Account}'.");
        }

        var futopt = ReadObject(sdk, "FutOpt");
        if (futopt is null)
        {
            return new FubonTradeOutcome(true, false, null, "FubonSDK.FutOpt was not found.");
        }

        var assembly = sdk.GetType().Assembly;
        var order = CreateFutOptOrder(assembly, spec, out var createError);
        if (order is null)
        {
            return new FubonTradeOutcome(true, false, null, createError);
        }

        var method = FindMethod(futopt.GetType(), "PlaceOrder", 2, 3);
        if (method is null)
        {
            return new FubonTradeOutcome(true, false, null, "FutOpt.PlaceOrder was not found.");
        }

        try
        {
            var result = InvokeTrading(method, futopt, account, order);
            return ReadTradeResult(result, spec.UserDef);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            return new FubonTradeOutcome(true, false, null, ex.InnerException.Message);
        }
        catch (Exception ex)
        {
            return new FubonTradeOutcome(true, false, null, ex.Message);
        }
    }

    public FubonTradeOutcome CancelOrder(string account, string brokerOrderId)
    {
        object? sdk;
        object? accountObject;
        object? orderResult;
        lock (_gate)
        {
            sdk = _sdk;
            accountObject = FindAccount(account);
            _orders.TryGetValue(brokerOrderId, out orderResult);
        }

        if (sdk is null)
        {
            return new FubonTradeOutcome(true, false, null, "Log in to the Fubon test environment before CancelOrder.");
        }

        if (orderResult is null)
        {
            return new FubonTradeOutcome(true, false, null, $"No FutOptOrderResult is stored for '{brokerOrderId}'. CancelOrder needs the object returned by PlaceOrder.");
        }

        if (accountObject is null)
        {
            return new FubonTradeOutcome(true, false, null, $"Login did not return futures account '{account}'.");
        }

        var futopt = ReadObject(sdk, "FutOpt");
        if (futopt is null)
        {
            return new FubonTradeOutcome(true, false, null, "FubonSDK.FutOpt was not found.");
        }

        var method = FindMethod(futopt.GetType(), "CancelOrder", 2, 3);
        if (method is null)
        {
            return new FubonTradeOutcome(true, false, null, "FutOpt.CancelOrder was not found.");
        }

        try
        {
            var result = InvokeTrading(method, futopt, accountObject, orderResult);
            return ReadTradeResult(result, brokerOrderId);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            return new FubonTradeOutcome(true, false, null, ex.InnerException.Message);
        }
        catch (Exception ex)
        {
            return new FubonTradeOutcome(true, false, null, ex.Message);
        }
    }

    public FubonMarketSubscribeOutcome SubscribeTrades(string symbol, bool afterHours)
    {
        object? sdk;
        lock (_gate)
        {
            sdk = _sdk;
        }

        if (sdk is null)
        {
            return new FubonMarketSubscribeOutcome(false, "Log in to the Fubon test environment before subscribing to trades.");
        }

        var future = ReadPath(sdk, "MarketData", "WebSocketClient", "FutureOption");
        if (future is null)
        {
            return new FubonMarketSubscribeOutcome(false, "FubonSDK.MarketData.WebSocketClient.FutureOption was not found.");
        }

        if (!TryBindMessage(future))
        {
            return new FubonMarketSubscribeOutcome(false, "FutureOption.OnMessage was not found.");
        }

        try
        {
            InvokeMaybeAsync(future, "Connect");
            InvokeSubscribe(future, symbol, afterHours);
            return new FubonMarketSubscribeOutcome(true, afterHours
                ? $"subscribed FutureOptionChannel.Trades {symbol} afterHours"
                : $"subscribed FutureOptionChannel.Trades {symbol}");
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            return new FubonMarketSubscribeOutcome(false, ex.InnerException.Message);
        }
        catch (Exception ex)
        {
            return new FubonMarketSubscribeOutcome(false, ex.Message);
        }
    }

    private string AttachSession(object sdk)
    {
        var missing = new List<string>();
        InvokeOptional(sdk, "InitRealtime");
        foreach (var name in new[] { "OnFutoptOrder", "OnFutoptOrderChanged", "OnFutoptFilled" })
        {
            if (!TryBindNotice(sdk, name))
            {
                missing.Add(name);
            }
        }

        return missing.Count == 0 ? "" : "Missing events: " + string.Join(", ", missing) + ".";
    }

    private bool TryBindNotice(object sdk, string eventName)
    {
        var ev = sdk.GetType().GetEvent(eventName, BindingFlags.Public | BindingFlags.Instance);
        if (ev?.EventHandlerType is null)
        {
            return false;
        }

        var handler = BindTwoArgumentHandler(ev.EventHandlerType, (code, data) =>
        {
            var notice = FubonBrokerNoticeReader.Read(eventName, code, data);
            if (data is not null)
            {
                RememberOrder(data);
            }

            Notice?.Invoke(notice);
        });
        if (handler is null)
        {
            return false;
        }

        ev.AddEventHandler(sdk, handler);
        return true;
    }

    private bool TryBindMessage(object future)
    {
        var ev = future.GetType().GetEvent("OnMessage", BindingFlags.Public | BindingFlags.Instance);
        if (ev?.EventHandlerType is null)
        {
            return false;
        }

        var handler = BindMessageHandler(ev.EventHandlerType, PublishMessage);
        if (handler is null)
        {
            return false;
        }

        ev.AddEventHandler(future, handler);
        return true;
    }

    private void PublishMessage(string message)
    {
        foreach (var tick in FubonTradePrintParser.Parse(message))
        {
            Trade?.Invoke(tick);
        }
    }

    private void RememberOrder(object data)
    {
        lock (_gate)
        {
            foreach (var key in new[] { ReadString(data, "orderNo", "OrderNo"), ReadString(data, "seqNo", "SeqNo"), ReadString(data, "userDef", "UserDef") })
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    _orders[key] = data;
                }
            }
        }
    }

    private object? FindAccount(string account)
    {
        foreach (var row in _accounts)
        {
            var id = ReadString(row, "account", "Account");
            var kind = ReadString(row, "accountType", "AccountType");
            if (string.Equals(id, account, StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrWhiteSpace(kind) || kind.Equals("futopt", StringComparison.OrdinalIgnoreCase)))
            {
                return row;
            }
        }

        return null;
    }

    private FubonTradeOutcome ReadTradeResult(object? result, string fallbackId)
    {
        if (result is null)
        {
            return new FubonTradeOutcome(true, false, null, "Fubon SDK returned an empty trade result.");
        }

        var success = ReadBool(result, "isSuccess", "IsSuccess");
        var message = ReadString(result, "message", "Message");
        var data = ReadObject(result, "data", "Data");
        if (data is not null)
        {
            RememberOrder(data);
        }

        var orderNo = data is null ? null : ReadString(data, "orderNo", "OrderNo") ?? ReadString(data, "seqNo", "SeqNo");
        return new FubonTradeOutcome(true, success, orderNo ?? fallbackId, message);
    }

    private static object? CreateFutOptOrder(Assembly assembly, FubonFuturesOrderSpec spec, out string error)
    {
        var orderType = assembly.GetType("FubonNeo.Sdk.FutOptOrder", throwOnError: false);
        if (orderType is null)
        {
            error = "FubonNeo.Sdk.FutOptOrder was not found.";
            return null;
        }

        var buySell = Enum.Parse(RequireEnum(assembly, "FubonNeo.Sdk.BsAction"), spec.BuySell);
        var market = Enum.Parse(RequireEnum(assembly, "FubonNeo.Sdk.FutOptMarketType"), spec.MarketType);
        var priceType = Enum.Parse(RequireEnum(assembly, "FubonNeo.Sdk.FutOptPriceType"), spec.PriceType);
        var timeInForce = Enum.Parse(RequireEnum(assembly, "FubonNeo.Sdk.TimeInForce"), spec.TimeInForce);
        var kind = Enum.Parse(RequireEnum(assembly, "FubonNeo.Sdk.FutOptOrderType"), spec.OrderType);
        object?[] withUser = [buySell, spec.Symbol, null, null, spec.Price, spec.Lot, market, priceType, timeInForce, kind, spec.UserDef];
        object?[] withoutUser = [buySell, spec.Symbol, null, null, spec.Price, spec.Lot, market, priceType, timeInForce, kind];
        foreach (var args in new[] { withUser, withoutUser })
        {
            if (TryConstruct(orderType, args, out var order))
            {
                error = "";
                return order;
            }
        }

        error = "FutOptOrder constructor did not match Buy, symbol, leg2, leg symbol, price, lot, market, price type, time in force, order type, userDef. "
            + DescribeConstructors(orderType);
        return null;
    }

    private static Type RequireEnum(Assembly assembly, string name)
    {
        var type = assembly.GetType(name, throwOnError: false);
        if (type is null || !type.IsEnum)
        {
            throw new InvalidOperationException($"{name} was not found on the Fubon SDK assembly.");
        }

        return type;
    }

    private static bool TryConstruct(Type type, object?[] args, out object? instance)
    {
        instance = null;
        foreach (var ctor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
        {
            var parameters = ctor.GetParameters();
            if (parameters.Length != args.Length)
            {
                continue;
            }

            var invoke = new object?[parameters.Length];
            var match = true;
            for (var i = 0; i < parameters.Length; i++)
            {
                if (!TryBind(parameters[i].ParameterType, args[i], out invoke[i]))
                {
                    match = false;
                    break;
                }
            }

            if (!match)
            {
                continue;
            }

            try
            {
                instance = ctor.Invoke(invoke);
                return true;
            }
            catch (TargetInvocationException)
            {
            }
        }

        return false;
    }

    private static bool TryBind(Type parameterType, object? value, out object? bound)
    {
        bound = value;
        if (value is null)
        {
            return !parameterType.IsValueType || Nullable.GetUnderlyingType(parameterType) is not null;
        }

        var target = Nullable.GetUnderlyingType(parameterType) ?? parameterType;
        if (target.IsInstanceOfType(value))
        {
            return true;
        }

        if (target.IsEnum && value is string text)
        {
            bound = Enum.Parse(target, text);
            return true;
        }

        if (target == typeof(string))
        {
            bound = Convert.ToString(value, CultureInfo.InvariantCulture);
            return true;
        }

        try
        {
            bound = Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static MethodInfo? FindMethod(Type type, string name, int min, int max) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(method => method.Name == name)
            .Where(method => method.GetParameters().Length >= min && method.GetParameters().Length <= max)
            .OrderBy(method => method.GetParameters().Length)
            .FirstOrDefault();

    private static object? InvokeTrading(MethodInfo method, object target, object account, object order)
    {
        var count = method.GetParameters().Length;
        return count switch
        {
            2 => method.Invoke(target, [account, order]),
            _ => method.Invoke(target, [account, order, false]),
        };
    }

    private static void InvokeSubscribe(object future, string symbol, bool afterHours)
    {
        var methods = future.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(method => method.Name == "Subscribe" && method.GetParameters().Length == 2)
            .ToArray();
        var channelMethod = methods.FirstOrDefault(method => method.GetParameters()[1].ParameterType == typeof(string));
        if (!afterHours && channelMethod is not null)
        {
            var channel = Enum.Parse(channelMethod.GetParameters()[0].ParameterType, "Trades");
            Wait(channelMethod.Invoke(future, [channel, symbol]));
            return;
        }

        var paramsMethod = methods.FirstOrDefault(method => method.GetParameters()[1].ParameterType.Name.Contains("FutureOptionParams", StringComparison.Ordinal));
        if (paramsMethod is null)
        {
            throw new InvalidOperationException("FutureOption.Subscribe(FutureOptionChannel, string|FutureOptionParams) was not found.");
        }

        var channelType = paramsMethod.GetParameters()[0].ParameterType;
        var paramsType = paramsMethod.GetParameters()[1].ParameterType;
        var args = Activator.CreateInstance(paramsType) ?? throw new InvalidOperationException("Could not create FutureOptionParams.");
        SetProperty(args, "Symbol", symbol);
        SetProperty(args, "AfterHours", afterHours);
        var trades = Enum.Parse(channelType, "Trades");
        Wait(paramsMethod.Invoke(future, [trades, args]));
    }

    private static void InvokeOptional(object target, string name)
    {
        var method = target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(candidate => candidate.Name == name && candidate.GetParameters().Length == 0);
        if (method is null)
        {
            return;
        }

        Wait(method.Invoke(target, null));
    }

    private static void InvokeMaybeAsync(object target, string name)
    {
        var method = target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(candidate => candidate.Name == name)
            .OrderBy(candidate => candidate.GetParameters().Length)
            .FirstOrDefault();
        if (method is null)
        {
            throw new InvalidOperationException($"FutureOption.{name} was not found.");
        }

        var parameters = method.GetParameters();
        var args = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].HasDefaultValue)
            {
                args[i] = parameters[i].DefaultValue;
            }
            else if (parameters[i].ParameterType == typeof(CancellationToken))
            {
                args[i] = CancellationToken.None;
            }
            else
            {
                throw new InvalidOperationException($"FutureOption.{name} parameter '{parameters[i].Name}' has no default.");
            }
        }

        Wait(method.Invoke(target, args));
    }

    private static void Wait(object? result)
    {
        if (result is Task task)
        {
            task.GetAwaiter().GetResult();
        }
    }

    private static Delegate? BindTwoArgumentHandler(Type handlerType, Action<string, object?> callback)
    {
        var invoke = handlerType.GetMethod("Invoke");
        var parameters = invoke?.GetParameters();
        if (parameters is not { Length: 2 } || parameters[0].ParameterType != typeof(string))
        {
            return null;
        }

        var code = Expression.Parameter(parameters[0].ParameterType, "code");
        var data = Expression.Parameter(parameters[1].ParameterType, "data");
        var call = Expression.Call(
            Expression.Constant(callback),
            typeof(Action<string, object?>).GetMethod("Invoke")!,
            code,
            Expression.Convert(data, typeof(object)));
        return Expression.Lambda(handlerType, call, code, data).Compile();
    }

    private static Delegate? BindMessageHandler(Type handlerType, Action<string> callback)
    {
        var invoke = handlerType.GetMethod("Invoke");
        var parameters = invoke?.GetParameters();
        if (parameters is null)
        {
            return null;
        }

        if (parameters.Length == 1 && parameters[0].ParameterType == typeof(string))
        {
            var message = Expression.Parameter(typeof(string), "message");
            var call = Expression.Call(Expression.Constant(callback), typeof(Action<string>).GetMethod("Invoke")!, message);
            return Expression.Lambda(handlerType, call, message).Compile();
        }

        if (parameters.Length == 2 && parameters[1].ParameterType == typeof(string))
        {
            var sender = Expression.Parameter(parameters[0].ParameterType, "sender");
            var message = Expression.Parameter(typeof(string), "message");
            var call = Expression.Call(Expression.Constant(callback), typeof(Action<string>).GetMethod("Invoke")!, message);
            return Expression.Lambda(handlerType, call, sender, message).Compile();
        }

        return null;
    }

    private static object? ReadPath(object root, params string[] names)
    {
        object? current = root;
        foreach (var name in names)
        {
            if (current is null)
            {
                return null;
            }

            current = ReadObject(current, name);
        }

        return current;
    }

    private static void SetProperty(object target, string name, object? value)
    {
        var property = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        if (property is null || !property.CanWrite)
        {
            throw new InvalidOperationException($"{target.GetType().Name}.{name} was not found.");
        }

        property.SetValue(target, value);
    }

    private static IEnumerable<object> Enumerate(object? data)
    {
        if (data is not System.Collections.IEnumerable rows)
        {
            yield break;
        }

        foreach (var row in rows)
        {
            if (row is not null)
            {
                yield return row;
            }
        }
    }

    private static IReadOnlyList<FubonTradingAccount> ReadAccounts(object? data)
    {
        var accounts = new List<FubonTradingAccount>();
        foreach (var row in Enumerate(data))
        {
            accounts.Add(new FubonTradingAccount(
                ReadString(row, "name", "Name") ?? "",
                ReadString(row, "account", "Account") ?? "",
                ReadString(row, "branchNo", "BranchNo") ?? "",
                ReadString(row, "accountType", "AccountType") ?? ""));
        }

        return accounts;
    }

    private static bool ReadBool(object target, params string[] names)
    {
        var value = ReadObject(target, names);
        return value is bool flag && flag;
    }

    private static string? ReadString(object target, params string[] names) => ReadObject(target, names)?.ToString();

    private static object? ReadObject(object target, params string[] names)
    {
        foreach (var name in names)
        {
            var property = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (property is not null)
            {
                return property.GetValue(target);
            }
        }

        return null;
    }

    private static string DescribeConstructors(Type type)
    {
        var ctors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        if (ctors.Length == 0)
        {
            return "No public constructors.";
        }

        return string.Join("; ", ctors.Select(ctor => "(" + string.Join(", ", ctor.GetParameters().Select(parameter => parameter.ParameterType.Name)) + ")"));
    }
}

internal interface IFubonSdkTransport
{
    event Action<FubonBrokerNotice>? Notice;

    event Action<Tick>? Trade;

    FubonSdkLoginOutcome Login(FubonLoginCredentials credentials);

    void Logout();

    FubonTradeOutcome PlaceOrder(FubonFuturesOrderSpec spec);

    FubonTradeOutcome CancelOrder(string account, string brokerOrderId);

    FubonMarketSubscribeOutcome SubscribeTrades(string symbol, bool afterHours);
}

internal static class FubonBrokerNoticeReader
{
    public static FubonBrokerNotice Read(string eventName, string code, object? data)
    {
        var kind = eventName switch
        {
            "OnFutoptFilled" => "filled",
            "OnFutoptOrderChanged" => "changed",
            _ => "order",
        };
        if (data is null)
        {
            return new FubonBrokerNotice(kind, code, null, null, null, null, null);
        }

        return new FubonBrokerNotice(
            kind,
            code,
            ReadString(data, "orderNo", "OrderNo") ?? ReadString(data, "seqNo", "SeqNo") ?? ReadString(data, "filledNo", "FilledNo"),
            ReadString(data, "symbol", "Symbol"),
            ReadInt(data, "status", "Status"),
            ReadInt(data, "filledLot", "FilledLot") ?? ReadInt(data, "lot", "Lot"),
            ReadString(data, "errorMessage", "ErrorMessage"));
    }

    private static int? ReadInt(object target, params string[] names)
    {
        var value = Read(target, names);
        return value switch
        {
            int number => number,
            long number => (int)number,
            _ => int.TryParse(value?.ToString(), out var parsed) ? parsed : null,
        };
    }

    private static string? ReadString(object target, params string[] names) => Read(target, names)?.ToString();

    private static object? Read(object target, params string[] names)
    {
        foreach (var name in names)
        {
            var property = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (property is not null)
            {
                return property.GetValue(target);
            }
        }

        return null;
    }
}

internal static class FubonTradePrintParser
{
    public static IReadOnlyList<Tick> Parse(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            if (!root.TryGetProperty("event", out var eventName) || eventName.GetString() != "data")
            {
                return [];
            }

            if (root.TryGetProperty("channel", out var channel) && channel.GetString() != "trades")
            {
                return [];
            }

            if (!root.TryGetProperty("data", out var data))
            {
                return [];
            }

            if (data.TryGetProperty("isTrial", out var trial) && trial.ValueKind == JsonValueKind.True)
            {
                return [];
            }

            if (!data.TryGetProperty("trades", out var trades) || trades.GetArrayLength() == 0)
            {
                return [];
            }

            var print = trades[0];
            var price = print.TryGetProperty("price", out var priceValue) ? priceValue.GetDouble() : 0;
            var size = print.TryGetProperty("size", out var sizeValue) ? sizeValue.GetDouble() : 0;
            if (price <= 0 || size < 0)
            {
                return [];
            }

            var symbol = data.TryGetProperty("symbol", out var symbolValue) ? symbolValue.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(symbol))
            {
                return [];
            }

            double? bid = print.TryGetProperty("bid", out var bidValue) && bidValue.ValueKind == JsonValueKind.Number ? bidValue.GetDouble() : null;
            double? ask = print.TryGetProperty("ask", out var askValue) && askValue.ValueKind == JsonValueKind.Number ? askValue.GetDouble() : null;
            long? serial = data.TryGetProperty("serial", out var serialValue) && serialValue.ValueKind == JsonValueKind.Number ? serialValue.GetInt64() : null;
            var time = data.TryGetProperty("time", out var timeValue) && timeValue.ValueKind == JsonValueKind.Number
                ? FromEpoch(timeValue.GetInt64())
                : DateTimeOffset.UnixEpoch;
            return [new Tick(time, symbol, price, size, bid, ask, serial)];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static DateTimeOffset FromEpoch(long value)
    {
        var scale = value > 10_000_000_000_000 ? TimeSpan.TicksPerSecond / 1_000_000 : TimeSpan.TicksPerSecond;
        if (value > 10_000_000_000 && value < 10_000_000_000_000)
        {
            scale = TimeSpan.TicksPerMillisecond;
        }

        return DateTimeOffset.UnixEpoch.AddTicks(value * scale);
    }
}
