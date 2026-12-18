namespace MarketProfile.Core;

/// <summary>
/// Źródło danych z kontraktem ciągłym (futures z rolowaniem): które kontrakty obowiązywały w jakim czasie.
/// Pusty harmonogram – instrument bez rolowania (akcja, indeks, futures z podanym miesiącem).
/// </summary>
public interface IContinuousFutureSource
{
    /// <summary>Odcinki czasu z kontraktem aktywnym w każdym z nich (do bieżącego włącznie).</summary>
    IReadOnlyList<FuturesPeriod> ContractSchedule { get; }

    /// <summary>Okres bieżącego kontraktu (od rolowania z poprzedniego) – null bez rolowania.</summary>
    FuturesPeriod? CurrentPeriod { get; }
}
