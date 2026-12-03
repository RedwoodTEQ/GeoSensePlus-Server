using System;

namespace GeoSensePlus.Mqtt;

/// <summary>
/// Matching of received topics against subscribed topic filters, following the MQTT topic wildcard rules:
/// "+" matches exactly one topic level, "#" must be the last level of the filter and matches all
/// remaining levels, including none.
/// </summary>
public static class MqttTopicMatcher
{
    public static bool IsMatch(string topic, string filter)
    {
        if (string.IsNullOrEmpty(topic) || string.IsNullOrEmpty(filter))
            return false;

        ReadOnlySpan<char> t = topic;
        ReadOnlySpan<char> f = filter;

        while (true)
        {
            int tSlash = t.IndexOf('/');
            int fSlash = f.IndexOf('/');

            ReadOnlySpan<char> tLevel = tSlash < 0 ? t : t[..tSlash];
            ReadOnlySpan<char> fLevel = fSlash < 0 ? f : f[..fSlash];

            if (fLevel.Length == 1 && fLevel[0] == '#')
            {
                // '#' must be the last level of the filter, so if we see it here, it's a match
                if (fSlash >= 0) return false;
                return true;
            }

            // '+' matches any single level; otherwise, perform an exact comparison
            if (!(fLevel.Length == 1 && fLevel[0] == '+') && !fLevel.SequenceEqual(tLevel))
                return false;

            // filter has reached the end: topic must also reach the end
            if (fSlash < 0)
                return tSlash < 0;

            // topic has reached the end but filter still has levels:
            // only succeeds if the remaining part is exactly "#" (matches zero levels)
            if (tSlash < 0)
            {
                ReadOnlySpan<char> rest = f[(fSlash + 1)..];
                return rest.Length == 1 && rest[0] == '#';
            }

            t = t[(tSlash + 1)..];
            f = f[(fSlash + 1)..];
        }
    }
}
