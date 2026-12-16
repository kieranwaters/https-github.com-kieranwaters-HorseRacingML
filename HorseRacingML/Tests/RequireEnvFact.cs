using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace HorseRacingML.Tests
{
    /// <summary>
    /// A <see cref="FactAttribute"/> that skips at discovery time when an
    /// environment variable is unset (or not equal to an expected value).
    /// xUnit v2 has no Assert.Skip/SkipException runtime API, so conditional
    /// tests must be skipped by the discoverer; without this, the previous
    /// pattern of silently returning from the test body reported a pass for
    /// work that never ran.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    [XunitTestCaseDiscoverer("HorseRacingML.Tests.RequireEnvFactDiscoverer", "HorseRacingML.Tests")]
    public sealed class RequireEnvFactAttribute : FactAttribute
    {
        public RequireEnvFactAttribute(string environmentVariable, string? expectedValue = null)
        {
            // Stored only for discoverer introspection via attribute data;
            // the discoverer reads the constructor arguments.
            EnvironmentVariable = environmentVariable;
            ExpectedValue = expectedValue;
        }

        public string EnvironmentVariable { get; }

        public string? ExpectedValue { get; }
    }

    public sealed class RequireEnvFactDiscoverer : IXunitTestCaseDiscoverer
    {
        private readonly IMessageSink _diagnosticMessageSink;

        public RequireEnvFactDiscoverer(IMessageSink diagnosticMessageSink)
        {
            _diagnosticMessageSink = diagnosticMessageSink;
        }

        public IEnumerable<IXunitTestCase> Discover(
            ITestFrameworkDiscoveryOptions discoveryOptions,
            ITestMethod testMethod,
            IAttributeInfo factAttribute)
        {
            var arguments = factAttribute.GetConstructorArguments();
            var environmentVariable = arguments.ElementAtOrDefault(0)?.ToString();
            var expectedValue = arguments.Count() > 1 ? arguments.ElementAtOrDefault(1)?.ToString() : null;
            var actualValue = string.IsNullOrEmpty(environmentVariable)
                ? null
                : Environment.GetEnvironmentVariable(environmentVariable);
            var satisfied = expectedValue is null
                ? !string.IsNullOrWhiteSpace(actualValue)
                : string.Equals(actualValue, expectedValue, StringComparison.Ordinal);

            if (!satisfied)
            {
                var expectation = expectedValue is null
                    ? "is not set"
                    : $"is not '{expectedValue}'";
                yield return new XunitSkippedDataRowTestCase(
                    _diagnosticMessageSink,
                    discoveryOptions.MethodDisplayOrDefault(),
                    discoveryOptions.MethodDisplayOptionsOrDefault(),
                    testMethod,
                    $"Environment variable {environmentVariable} {expectation}.",
                    Array.Empty<object>());
            }
            else
            {
                yield return new XunitTestCase(
                    _diagnosticMessageSink,
                    discoveryOptions.MethodDisplayOrDefault(),
                    discoveryOptions.MethodDisplayOptionsOrDefault(),
                    testMethod,
                    Array.Empty<object>());
            }
        }
    }
}
