namespace Edamichi.Views;

/// <summary>「3 日前」のような相対表記。</summary>
public static class RelativeTime
{
    public static string Format(DateTimeOffset t) => Format(t, DateTimeOffset.Now);

    public static string Format(DateTimeOffset t, DateTimeOffset now)
    {
        var d = now - t;
        if (d < TimeSpan.Zero) return L("これから");
        if (d.TotalSeconds < 60) return L("たった今");
        if (d.TotalMinutes < 60) return L($"{(int)d.TotalMinutes} 分前");
        if (d.TotalHours < 24) return L($"{(int)d.TotalHours} 時間前");
        if (d.TotalDays < 2) return L("昨日");
        if (d.TotalDays < 30) return L($"{(int)d.TotalDays} 日前");
        if (d.TotalDays < 365) return L($"{(int)(d.TotalDays / 30)} か月前");
        return L($"{(int)(d.TotalDays / 365)} 年前");
    }
}
