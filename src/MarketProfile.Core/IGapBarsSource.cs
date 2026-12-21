namespace MarketProfile.Core;

/// <summary>
/// Źródło danych, które uzupełnia długą przerwę w danych na żywo świecami 1-min z historii brokera (gdy transakcji
/// z przerwy jest za dużo, żeby pobrać je pojedynczo). Świece dotyczą minut, z których nie przyszedł żaden tick.
/// </summary>
public interface IGapBarsSource
{
    /// <summary>Świece 1-min z przerwy w danych (chronologicznie). Wywoływane z wątku w tle.</summary>
    event EventHandler<IReadOnlyList<Bar>>? GapBarsReceived;
}
