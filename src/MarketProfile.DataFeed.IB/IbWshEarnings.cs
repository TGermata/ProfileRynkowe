using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using IBApi;
using MarketProfile.Core;

namespace MarketProfile.DataFeed.IB;

/// <summary>Termin wyników spółki z Wall Street Horizon (przez TWS): data i pora (przed otwarciem / po zamknięciu).</summary>
/// <param name="TimeOfDay">Pora z WSH (np. „BEFORE_MARKET”, „AFTER_MARKET”), null – nieznana.</param>
public sealed record WshEarning(string Symbol, DateOnly Date, string? TimeOfDay)
{
    /// <summary>Czy przed otwarciem sesji.</summary>
    public bool BeforeOpen => TimeOfDay is { } t &&
                              (t.Contains("BEFORE", StringComparison.OrdinalIgnoreCase) || t.Contains("BMO", StringComparison.OrdinalIgnoreCase) ||
                               t.Contains("PRE", StringComparison.OrdinalIgnoreCase));

    /// <summary>Czy po zamknięciu sesji.</summary>
    public bool AfterClose => TimeOfDay is { } t &&
                              (t.Contains("AFTER", StringComparison.OrdinalIgnoreCase) || t.Contains("AMC", StringComparison.OrdinalIgnoreCase) ||
                               t.Contains("POST", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Wynik pobrania terminów wyników: terminy i błędy (np. brak subskrypcji WSH, nieznaleziony symbol).</summary>
public sealed record WshEarningsResult(IReadOnlyList<WshEarning> Earnings, IReadOnlyList<string> Errors);

/// <summary>
/// Odczyt odpowiedzi Wall Street Horizon (<c>wshEventData</c> – JSON). Format nie jest dokładnie opisany przez IB, dlatego
/// odczyt jest tolerancyjny: szukamy w całym dokumencie obiektów wydarzenia wyników (typ „wshe_ed” / „earnings”) i bierzemy
/// z nich datę wyników (earnings_date, potem index_date / date) oraz porę dnia (time_of_day itp.).
/// </summary>
public static class WshEarningsParser
{
    private static readonly string[] DateKeys = ["earnings_date", "earningsDate", "index_date", "indexDate", "date", "event_date"];
    private static readonly string[] TimeKeys = ["time_of_day", "timeOfDay", "earnings_time", "time"];

    public static IReadOnlyList<WshEarning> Parse(string json, string symbol)
    {
        var result = new List<WshEarning>();
        try
        {
            using var document = JsonDocument.Parse(json);
            Walk(document.RootElement, symbol, result);
        }
        catch (JsonException)
        {
            // nieczytelna odpowiedź – brak terminów (surowa treść w dzienniku)
        }

        return [.. result.DistinctBy(e => e.Date).OrderBy(e => e.Date)];
    }

    private static void Walk(JsonElement element, string symbol, List<WshEarning> result)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, symbol, result);
                }

                break;

            case JsonValueKind.Object:
                if (IsEarningsEvent(element) && FindDate(element) is { } date)
                {
                    result.Add(new WshEarning(symbol, date, FindString(element, TimeKeys)));
                    break;
                }

                foreach (var property in element.EnumerateObject())
                {
                    Walk(property.Value, symbol, result);
                }

                break;
        }
    }

    private static bool IsEarningsEvent(JsonElement element)
    {
        foreach (var key in new[] { "event_type", "index_date_type", "eventType", "type" })
        {
            if (element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
                value.GetString() is { } text &&
                (text.Contains("wshe_ed", StringComparison.OrdinalIgnoreCase) || text.Contains("earning", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Data wyników – najpierw w samym obiekcie, potem w zagnieżdżonym „data”.</summary>
    private static DateOnly? FindDate(JsonElement element)
    {
        if (element.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
            FindString(data, DateKeys) is { } nested && ParseDate(nested) is { } nestedDate)
        {
            return nestedDate;
        }

        return FindString(element, DateKeys) is { } text ? ParseDate(text) : null;
    }

    private static string? FindString(JsonElement element, IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            if (element.TryGetProperty(key, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            {
                return value.ToString();
            }
        }

        if (element.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in keys)
            {
                if (data.TryGetProperty(key, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                {
                    return value.ToString();
                }
            }
        }

        return null;
    }

    private static DateOnly? ParseDate(string text)
    {
        text = text.Trim();
        foreach (var format in new[] { "yyyyMMdd", "yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ssZ" })
        {
            if (DateTime.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var date))
            {
                return DateOnly.FromDateTime(date);
            }
        }

        return null;
    }
}

/// <summary>
/// Terminy wyników spółek z Wall Street Horizon przez TWS API (wymaga subskrypcji WSH w IBKR): osobne połączenie
/// (własny Client ID), wyszukanie kontraktów akcji (SMART, USD), <c>reqWshMetaData</c> i <c>reqWshEventData</c> dla każdej
/// spółki. Przed użyciem trzeba wywołać <see cref="IbApiLoader.Use"/>.
/// </summary>
public sealed class IbWshEarningsClient : IAsyncDisposable
{
    private const int MetaRequestId = 500;
    private const int FirstContractRequestId = 1_000;
    private const int FirstEventRequestId = 2_000;

    private readonly IbConnectionSettings _settings;
    private readonly EReaderMonitorSignal _signal = new();
    private readonly EClientSocket _client;
    private readonly TaskCompletionSource<bool> _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<string>> _pending = new();
    private volatile bool _disconnecting;

    public IbWshEarningsClient(IbConnectionSettings settings)
    {
        _settings = settings;
        _client = new EClientSocket(new Wrapper(this), _signal);
    }

    private string LogCategory => $"IB#{_settings.ClientId} WSH";

    /// <summary>Terminy wyników spółek w zakresie dat. Błąd połączenia – wyjątek; błędy poszczególnych spółek – w wyniku.</summary>
    public async Task<WshEarningsResult> GetEarningsAsync(IReadOnlyList<string> symbols, DateOnly from, DateOnly to,
        CancellationToken cancellationToken = default)
    {
        await Task.Run(() => _client.eConnect(_settings.Host, _settings.Port, _settings.ClientId), cancellationToken).ConfigureAwait(false);
        if (!_client.IsConnected())
        {
            throw new InvalidOperationException($"Brak połączenia z TWS na {_settings.Host}:{_settings.Port}.");
        }

        var reader = new EReader(_client, _signal);
        reader.Start();
        new Thread(() =>
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            Thread.CurrentThread.CurrentUICulture = CultureInfo.InvariantCulture;
            while (_client.IsConnected())
            {
                _signal.waitForSignal();
                try
                {
                    reader.processMsgs();
                }
                catch (Exception ex)
                {
                    AppLog.Warning(LogCategory, $"błąd odczytu wiadomości: {ex.Message}");
                }
            }
        })
        { IsBackground = true, Name = "IB WSH" }.Start();

        await _connected.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);

        var errors = new List<string>();
        var earnings = new List<WshEarning>();

        // Metadane WSH – IB wymaga ich przed zapytaniem o wydarzenia; tu wychodzi też brak subskrypcji.
        try
        {
            await Request(MetaRequestId, () => _client.reqWshMetaData(MetaRequestId), TimeSpan.FromSeconds(15), cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            return new WshEarningsResult([], [$"Wall Street Horizon niedostępny: {ex.Message}"]);
        }

        var index = 0;
        foreach (var symbol in symbols.Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).Distinct())
        {
            var contractId = FirstContractRequestId + index;
            var eventId = FirstEventRequestId + index;
            index++;
            try
            {
                var conId = await LookupConIdAsync(contractId, symbol, cancellationToken);
                if (conId is null)
                {
                    errors.Add($"{symbol}: nie znaleziono akcji w IB");
                    continue;
                }

                var request = new WshEventData(conId.Value, false, false, false,
                    from.ToString("yyyyMMdd", CultureInfo.InvariantCulture), to.ToString("yyyyMMdd", CultureInfo.InvariantCulture), 100);
                var json = await Request(eventId, () => _client.reqWshEventData(eventId, request), TimeSpan.FromSeconds(20), cancellationToken);
                var parsed = WshEarningsParser.Parse(json, symbol);
                if (parsed.Count == 0)
                {
                    AppLog.Info(LogCategory, $"{symbol}: brak terminów wyników w odpowiedzi WSH: {Shorten(json)}");
                }

                earnings.AddRange(parsed);
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
            {
                errors.Add($"{symbol}: {ex.Message}");
            }
        }

        return new WshEarningsResult(earnings, errors);
    }

    private readonly ConcurrentDictionary<int, TaskCompletionSource<int?>> _contracts = new();

    private async Task<int?> LookupConIdAsync(int requestId, string symbol, CancellationToken cancellationToken)
    {
        var pending = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _contracts[requestId] = pending;
        _client.reqContractDetails(requestId, new Contract { Symbol = symbol, SecType = "STK", Exchange = "SMART", Currency = "USD" });
        try
        {
            return await pending.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private async Task<string> Request(int requestId, Action send, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[requestId] = pending;
        send();
        try
        {
            return await pending.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException("TWS nie odpowiedział (przekroczony czas)");
        }
        finally
        {
            _pending.TryRemove(requestId, out _);
        }
    }

    private void OnError(int id, int code, string message)
    {
        if (code is >= 2100 and < 2200 or 10167)
        {
            return; // komunikaty informacyjne
        }

        if (_pending.TryRemove(id, out var pending))
        {
            pending.TrySetException(new InvalidOperationException($"błąd IB {code}: {message}"));
        }
        else if (_contracts.TryRemove(id, out var contract))
        {
            contract.TrySetResult(null);
        }
        else if (id > 0)
        {
            AppLog.Warning(LogCategory, $"zapytanie {id}: błąd {code}: {message}");
        }
    }

    private static string Shorten(string text) => text.Length <= 400 ? text : text[..400] + "…";

    public ValueTask DisposeAsync()
    {
        _disconnecting = true;
        try
        {
            if (_client.IsConnected())
            {
                _client.eDisconnect();
                _signal.issueSignal();
            }
        }
        catch (Exception)
        {
            // Rozłączanie – błąd bez znaczenia.
        }

        return ValueTask.CompletedTask;
    }

    private sealed class Wrapper(IbWshEarningsClient owner) : DefaultEWrapper
    {
        public override void nextValidId(int orderId) => owner._connected.TrySetResult(true);

        public override void error(int id, long errorTime, int errorCode, string errorMsg, string advancedOrderRejectJson) =>
            owner.OnError(id, errorCode, errorMsg);

        public override void error(string str) => AppLog.Warning(owner.LogCategory, str);

        public override void error(Exception e) => AppLog.Warning(owner.LogCategory, e.Message);

        public override void connectionClosed()
        {
            if (!owner._disconnecting)
            {
                AppLog.Warning(owner.LogCategory, "połączenie z TWS zostało zamknięte");
            }
        }

        public override void contractDetails(int reqId, ContractDetails contractDetails)
        {
            if (owner._contracts.TryRemove(reqId, out var pending))
            {
                pending.TrySetResult(contractDetails.Contract.ConId);
            }
        }

        public override void contractDetailsEnd(int reqId)
        {
            if (owner._contracts.TryRemove(reqId, out var pending))
            {
                pending.TrySetResult(null);
            }
        }

        public override void wshMetaData(int reqId, string dataJson)
        {
            if (owner._pending.TryGetValue(reqId, out var pending))
            {
                pending.TrySetResult(dataJson);
            }
        }

        public override void wshEventData(int reqId, string dataJson)
        {
            if (owner._pending.TryGetValue(reqId, out var pending))
            {
                pending.TrySetResult(dataJson);
            }
        }
    }
}
