using Jarvis.Framework.Kernel.Support;
using Jarvis.Framework.Shared.Support;
using NUnit.Framework;
using System;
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
            var elapsed = TimeSpan.FromSeconds(1);
            JarvisFrameworkKernelMetricsHelper.RecordProjectionDuration(key, key, key, elapsed);
            JarvisFrameworkKernelMetricsHelper.RecordRebuildProjectionDuration(key, key, key, elapsed);
            JarvisFrameworkKernelMetricsHelper.RecordAtomicProjectionDuration(key, elapsed);

            var counters = JarvisFrameworkMetricsHelper.Metrics.Snapshot.Get().Contexts
                .SelectMany(context => context.Counters);
            long Count(string name, string item) => counters.Single(c => c.Name == name)
                .Value.Items.Single(i => i.Item == item).Count;

            Assert.That(Count("prj-time", key), Is.EqualTo(TimeSpan.TicksPerSecond));
            Assert.That(Count("prj-slot-time", key), Is.EqualTo(TimeSpan.TicksPerSecond));
            Assert.That(Count("prj-event-time", key), Is.EqualTo(TimeSpan.TicksPerSecond));
            Assert.That(Count("prj-time-rebuild", key), Is.EqualTo(TimeSpan.TicksPerSecond));
            Assert.That(Count("prj-slot-time-rebuild", key), Is.EqualTo(TimeSpan.TicksPerSecond));
            Assert.That(Count("prj-event-time-rebuild", key), Is.EqualTo(TimeSpan.TicksPerSecond));
            Assert.That(Count("atomic-projection-time", key), Is.EqualTo(TimeSpan.TicksPerSecond));
            Assert.That(Count("prj-slow-event", $"{key}/{key}"), Is.EqualTo(1000));
        }
    }
}
