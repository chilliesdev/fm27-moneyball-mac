using System;
using System.Globalization;

namespace FM27MoneyballButton;

// Keep the published version until the worker accepts the entire pass.
// A second Continue can arrive while that acknowledgement is in flight.
internal sealed class RefreshCycle
{
    private string _published, _sending;
    internal bool HasPublished => _published!=null;
    internal bool Staging {get;private set;}
    internal bool Publishing => _sending!=null;

    private static string LastUpdated(string date) =>
        DateTime.TryParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day)
            ? "Last updated   ·   "+day.ToString("d MMM yyyy",CultureInfo.InvariantCulture)
            : "Cached";

    internal string Observe(bool synced,string date)
    {
        if(!HasPublished && synced)_published=LastUpdated(date);
        if(HasPublished && !synced)Staging=true;
        return Staging || Publishing ? _published : null;
    }

    internal bool BeginPublish(bool synced,string date,bool readingProfiles=false)
    {
        if(!Staging || !synced || readingProfiles || Publishing)return false;
        _sending=LastUpdated(date);
        Staging=false;
        return true;
    }

    internal void Finish(bool success)
    {
        if(success)_published=_sending;
        else Staging=true;
        _sending=null;
    }
}
