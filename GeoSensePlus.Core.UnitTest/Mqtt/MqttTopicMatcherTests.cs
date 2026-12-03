namespace GeoSensePlus.Core.UnitTest.Mqtt;

using GeoSensePlus.Mqtt;
using Xunit;

public class MqttTopicMatcherTests
{
    [Theory]
    [InlineData("hello", "hello", true)]
    [InlineData("hello", "hello/world", false)]
    [InlineData("hello/world", "hello", false)]
    [InlineData("factory/line1/temperature", "factory/line1/+", true)]
    [InlineData("factory/line1", "factory/line1/+", false)]                 // + needs exactly one level
    [InlineData("factory/line1/motor/speed", "factory/line1/+", false)]
    [InlineData("factory/line1/temperature", "+/line1/+", true)]
    [InlineData("factory/line1/temperature", "factory/+/+", true)]
    [InlineData("factory/line1/temperature", "factory/#", true)]
    [InlineData("factory", "factory/#", true)]                              // # matches the parent level too
    [InlineData("other/line1/temperature", "factory/#", false)]
    [InlineData("factory/line1/temperature", "#", true)]
    [InlineData("a/b", "+/+", true)]
    [InlineData("a", "+", true)]
    [InlineData("a/b", "+", false)]
    [InlineData("a/b/c", "a/#/c", false)]                                   // # is only valid as the last level
    public void IsMatch_FollowsMqttWildcardRules(string topic, string filter, bool expected)
    {
        Assert.Equal(expected, MqttTopicMatcher.IsMatch(topic, filter));
    }
}
