using Jarvis.Framework.Kernel.Support;
using Jarvis.Framework.Shared.Support;
using NUnit.Framework;
using System;
using System.Diagnostics;
using System.Linq;

namespace Jarvis.Framework.Tests.ProjectionEngineTests
{
    [TestFixture]
    public class ProjectionDurationTests
    {
        [Test]
        public void One_second_is_reported_in_TimeSpan_ticks_and_slow_events_in_milliseconds()
        {
            var key = nameof(ProjectionDurationTests);
            var start = Stopwatch.GetTimestamp();
            JarvisFrameworkKernelMetricsHelper.RecordProjectionDuration(
                key, key, key, start, start + Stopwatch.Frequency);

            var counters = JarvisFrameworkMetricsHelper.Metrics.Snapshot.Get().Contexts
                .SelectMany(context => context.Counters);
            long Count(string name, string item) => counters.Single(c => c.Name == name)
                .Value.Items.Single(i => i.Item == item).Count;

            Assert.That(Count("prj-time", key), Is.EqualTo(TimeSpan.TicksPerSecond));
            Assert.That(Count("prj-slot-time", key), Is.EqualTo(TimeSpan.TicksPerSecond));
            Assert.That(Count("prj-event-time", key), Is.EqualTo(TimeSpan.TicksPerSecond));
            Assert.That(Count("prj-slow-event", $"{key}/{key}"), Is.EqualTo(1000));
        }
    }
}
