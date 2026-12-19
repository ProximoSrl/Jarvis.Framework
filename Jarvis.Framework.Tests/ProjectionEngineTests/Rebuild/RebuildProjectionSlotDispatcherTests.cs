using Castle.Core.Logging;
using Fasterflect;
using Jarvis.Framework.Kernel.Events;
using Jarvis.Framework.Kernel.ProjectionEngine;
using Jarvis.Framework.Kernel.ProjectionEngine.Rebuild;
using Jarvis.Framework.Kernel.Support;
using Jarvis.Framework.Shared.Helpers;
using Jarvis.Framework.TestHelpers;
using Jarvis.Framework.Tests.EngineTests;
using NSubstitute;
using NUnit.Framework;
using System;
using System.Threading.Tasks;

namespace Jarvis.Framework.Tests.ProjectionEngineTests.Rebuild
{
    [TestFixture]
    public class RebuildProjectionSlotDispatcherTests
    {
        private RebuildProjectionSlotDispatcher sut;
        private IProjection[] projections;
        private const String slotName = "test";

        public void InitSut()
        {
            var config = new ProjectionEngineConfig();
            projections = new[] { new Projection(Substitute.For<ICollectionWrapper<SampleReadModel, String>>()) };
            sut = new RebuildProjectionSlotDispatcher(
                NullLogger.Instance,
                slotName,
                config,
                projections,
                4);

            //Needed to avoid crash on wrong metrics dispatch.
            JarvisFrameworkKernelMetricsHelper.CreateMeterForRebuildDispatcherBuffer(slotName, () => 0);
        }

        [Test]
        public async Task verify_finished_with_marker_events()
        {
            InitSut();
            await DispatchEventAsync(1).ConfigureAwait(false);
            Assert.That(sut.Finished, Is.False);
            await DispatchEventAsync(2).ConfigureAwait(false);
            Assert.That(sut.Finished, Is.False);
            await DispatchEventAsync(3).ConfigureAwait(false);
            Assert.That(sut.Finished, Is.False);
            await DispatchEventAsync(4).ConfigureAwait(false);
            Assert.That(sut.Finished, Is.False);
            await sut.DispatchEventAsync(UnwindedDomainEvent.LastEvent).ConfigureAwait(false);
            Assert.That(sut.Finished, Is.True);
        }

        [Test]
        public async Task DispatchStartEventAsync_advances_the_rebuild_checkpoint()
        {
            InitSut();
            Assert.That(sut.CheckpointToDispatch, Is.EqualTo(4));

            await sut.DispatchStartEventAsync(CreateEvent(1)).ConfigureAwait(false);

            Assert.That(sut.CheckpointToDispatch, Is.EqualTo(3));
            Assert.That(sut.Finished, Is.False);
        }

        private static SampleAggregateCreated CreateEvent(Int64 checkpointToken)
        {
            var evt = new SampleAggregateCreated()
            {
                MessageId = Guid.Parse("fc3e5f0a-c4f0-47d5-91cf-a1c87fee600f")
            };

            evt.AssignIdForTest(new SampleAggregateId(1));
            evt.SetPropertyValue(d => d.CheckpointToken, checkpointToken);

            return evt;
        }

        private async Task DispatchEventAsync(Int64 checkpointToken)
        {
            var evt = CreateEvent(checkpointToken);
            UnwindedDomainEvent uevt = new UnwindedDomainEvent();
            uevt.PartitionId = evt.AggregateId;
            uevt.CheckpointToken = checkpointToken;
            uevt.Event = evt;
            uevt.EventType = evt.GetType().Name;

            await sut.DispatchEventAsync(uevt).ConfigureAwait(false);
        }
    }
}
