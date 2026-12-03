using System;

namespace GeoSensePlus.Mqtt
{
    /// <summary>
    /// Matching of received topics against subscribed topic filters, following the MQTT topic wildcard rules:
    /// "+" matches exactly one topic level, "#" must be the last level of the filter and matches all
    /// remaining levels, including none.
    /// </summary>
    public static class MqttTopicMatcher
    {
        public static bool IsMatch(string topic, string filter)
        {
            var topicLevels = topic.Split('/');
            var filterLevels = filter.Split('/');

            for (var i = 0; i < filterLevels.Length; i++)
            {
                // the multi-level wildcard covers the parent level and everything below it,
                // so the topic may end here
                if (filterLevels[i] == "#")
                    return i == filterLevels.Length - 1;

                // the single-level wildcard needs exactly one level
                if (i >= topicLevels.Length)
                    return false;

                if (filterLevels[i] != "+" && filterLevels[i] != topicLevels[i])
                    return false;
            }

            return topicLevels.Length == filterLevels.Length;
        }
    }
}
