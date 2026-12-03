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
    [InlineData("factory", "#", true)]                                      // bare # matches any single-level topic
    [InlineData("a/b", "a/b/#", true)]                                      // # at end of filter, topic equals parent
    [InlineData("a/b", "a/#", true)]                                        // # swallows the remaining "b" level
    [InlineData("a", "a/+", false)]                                         // + cannot match zero levels
    [InlineData("a", "a/#/c", false)]                                       // illegal filter, even if topic ends before #
    [InlineData("a/b/c", "a/#/", false)]                                    // # followed by an empty level is illegal
    [InlineData("a//b", "a/+/b", true)]                                     // empty level is matched by +
    [InlineData("a//b", "a/+/+", true)]                                     // three levels including empty one
    [InlineData("a//b", "a/b", false)]                                      // empty level is not the same as missing level
    [InlineData("a/", "a/+", true)]                                         // trailing empty level is matched by +
    [InlineData("a/", "a", false)]                                          // trailing empty level is not "no level"
    [InlineData("+/+", "+/+", true)]                                        // literal + in topic is matched by wildcard +
    [InlineData("#", "#", true)]                                            // literal # as topic
    [InlineData("a/+", "a/+", true)]                                        // mixed literal wildcard topic
    [InlineData("Factory", "factory", false)]                               // topic matching is case-sensitive
    [InlineData("factory", "Factory", false)]                               // filter matching is case-sensitive
    [InlineData("/a", "+/a", true)]                                         // leading empty level is matched by +
    [InlineData("", "#", false)]                                            // empty topic or filter is invalid
    [InlineData("a", "", false)]
    [InlineData(null, "#", false)]
    [InlineData("a", null, false)]
    public void IsMatch_FollowsMqttWildcardRules(string topic, string filter, bool expected)
    {
        Assert.Equal(expected, MqttTopicMatcher.IsMatch(topic, filter));
    }
}
