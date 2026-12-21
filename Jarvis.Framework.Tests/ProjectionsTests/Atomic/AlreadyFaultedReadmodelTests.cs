using Castle.Core.Logging;
using Jarvis.Framework.Kernel.ProjectionEngine.Atomic;
using Jarvis.Framework.Kernel.ProjectionEngine.Atomic.Support;
using Jarvis.Framework.Kernel.ProjectionEngine.Client;
using Jarvis.Framework.Shared;
using Jarvis.Framework.Shared.Events;
using Jarvis.Framework.Shared.Helpers;
using Jarvis.Framework.Shared.ReadModel.Atomic;
using Jarvis.Framework.Tests.EngineTests;
using Jarvis.Framework.Tests.ProjectionsTests.Atomic.Support;
using MongoDB.Driver;
using NStore.Core.Persistence;
using NStore.Domain;
using NSubstitute;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Jarvis.Framework.Tests.ProjectionsTests.Atomic;

/// <summary>
/// Regression tests for issue #91: read models that are already faulted when loaded
/// must not be advanced nor persisted, and must not trigger event store reads.
/// </summary>
[TestFixture]
public class AlreadyFaultedReadmodelTests : AtomicProjectionEngineTestBase
{
    private static async Task<SimpleTestAtomicReadModel> CreateFaultedReadmodel(SampleAggregateId id, Changeset created)
    {
        var rm = new SimpleTestAtomicReadModel(id);
        rm.ProcessChangeset(created);
        rm.MarkAsFaulted(rm.ProjectedPosition);
        return await Task.FromResult(rm).ConfigureAwait(false);
    }

    private AtomicReadmodelProjectorHelper<SimpleTestAtomicReadModel> CreateHelper(IAtomicCollectionWrapper<SimpleTestAtomicReadModel> wrapper)
    {
        return new AtomicReadmodelProjectorHelper<SimpleTestAtomicReadModel>(
            wrapper,
            _container.Resolve<IAtomicReadModelFactory>(),
            Substitute.For<ILiveAtomicReadModelProcessor>(),
            NullLogger.Instance);
    }

    #region Handle

    [Test]
    public async Task Handle_already_faulted_readmodel_does_not_write()
    {
        var id = new SampleAggregateId(9101);
        var created = await ProcessEvent(new SampleAggregateCreated(), _ => id).ConfigureAwait(false);
        var touched = await ProcessEvent(new SampleAggregateTouched(), _ => id).ConfigureAwait(false);
        var faulted = await CreateFaultedReadmodel(id, created).ConfigureAwait(false);
        var version = faulted.AggregateVersion;
        var position = faulted.ProjectedPosition;

        var wrapper = Substitute.For<IAtomicCollectionWrapper<SimpleTestAtomicReadModel>>();
        wrapper.FindOneByIdAsync(id.AsString(), Arg.Any<CancellationToken>()).Returns(faulted);
        var sut = CreateHelper(wrapper);

        var result = await sut.Handle(touched.GetChunkPosition(), touched, id).ConfigureAwait(false);

        Assert.That(result, Is.Null);
        await wrapper.DidNotReceiveWithAnyArgs().UpdateVersionAsync(default, default).ConfigureAwait(false);
        await wrapper.DidNotReceiveWithAnyArgs().UpdateAsync(default, default).ConfigureAwait(false);
        await wrapper.DidNotReceiveWithAnyArgs().UpsertAsync(default, default).ConfigureAwait(false);
        Assert.That(faulted.AggregateVersion, Is.EqualTo(version));
        Assert.That(faulted.ProjectedPosition, Is.EqualTo(position));
        Assert.That(faulted.TouchCount, Is.EqualTo(0));
    }

    #endregion

    #region HandleManyAsync

    private IAtomicCollectionWrapper<SimpleTestAtomicReadModel> CreateBatchWrapper(List<SimpleTestAtomicReadModel> captured)
    {
        var wrapper = Substitute.For<IAtomicCollectionWrapper<SimpleTestAtomicReadModel>>();
        // HandleManyAsync loads readmodels with the mongo LINQ provider, so we read from the real collection.
        wrapper.AsQueryable().Returns(_ => _collection.AsQueryable());
        wrapper
            .UpsertBatchAsync(Arg.Do<IEnumerable<SimpleTestAtomicReadModel>>(m => captured.AddRange(m)), Arg.Any<BatchWriteOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        return wrapper;
    }

    [Test]
    public async Task HandleManyAsync_mixed_batch_skips_already_faulted_readmodels()
    {
        var faultedId = new SampleAggregateId(9201);
        var healthyId = new SampleAggregateId(9202);
        var newlyFaultingId = new SampleAggregateId(9203);

        var faultedCreated = await ProcessEvent(new SampleAggregateCreated(), _ => faultedId).ConfigureAwait(false);
        var faultedTouched = await ProcessEvent(new SampleAggregateTouched(), _ => faultedId).ConfigureAwait(false);
        var healthyCreated = await ProcessEvent(new SampleAggregateCreated(), _ => healthyId).ConfigureAwait(false);
        var healthyTouched = await ProcessEvent(new SampleAggregateTouched(), _ => healthyId).ConfigureAwait(false);
        var faultingCreated = await ProcessEvent(new SampleAggregateCreated(), _ => newlyFaultingId).ConfigureAwait(false);
        var faultingTouched1 = await ProcessEvent(new SampleAggregateTouched(), _ => newlyFaultingId).ConfigureAwait(false);
        var faultingTouched2 = await ProcessEvent(new SampleAggregateTouched(), _ => newlyFaultingId).ConfigureAwait(false);

        var faulted = await CreateFaultedReadmodel(faultedId, faultedCreated).ConfigureAwait(false);
        var healthy = new SimpleTestAtomicReadModel(healthyId);
        healthy.ProcessChangeset(healthyCreated);
        var faulting = new SimpleTestAtomicReadModel(newlyFaultingId);
        faulting.ProcessChangeset(faultingCreated);
        faulting.ProcessChangeset(faultingTouched1);
        await _collection.InsertManyAsync(new[] { faulted, healthy, faulting }).ConfigureAwait(false);

        var captured = new List<SimpleTestAtomicReadModel>();
        var sut = CreateHelper(CreateBatchWrapper(captured));

        // A second touch throws (TouchCount 1 >= TouchMax 1), faulting that readmodel during dispatch,
        // while the healthy readmodel (TouchCount 0) is projected normally.
        SimpleTestAtomicReadModel.TouchMax = 1;
        var results = (await sut.HandleManyAsync(new[]
        {
            new AtomicReadmodelProjectionItem(faultedTouched.GetChunkPosition(), faultedTouched, faultedId),
            new AtomicReadmodelProjectionItem(healthyTouched.GetChunkPosition(), healthyTouched, healthyId),
            new AtomicReadmodelProjectionItem(faultingTouched2.GetChunkPosition(), faultingTouched2, newlyFaultingId),
        }).ConfigureAwait(false)).ToList();

        Assert.That(results.Select(r => r.Readmodel.Id), Does.Not.Contain(faultedId.AsString()));
        Assert.That(captured.Select(r => r.Id), Does.Not.Contain(faultedId.AsString()));

        var savedHealthy = captured.Single(r => r.Id == healthyId.AsString());
        Assert.That(savedHealthy.Faulted, Is.False);
        Assert.That(savedHealthy.AggregateVersion, Is.EqualTo(healthyTouched.AggregateVersion));
        Assert.That(savedHealthy.TouchCount, Is.EqualTo(1));

        var savedFaulting = captured.Single(r => r.Id == newlyFaultingId.AsString());
        Assert.That(savedFaulting.Faulted, Is.True, "readmodel faulting during this batch must be persisted");

        var stored = await _collection.Find(r => r.Id == faultedId.AsString()).SingleAsync().ConfigureAwait(false);
        Assert.That(stored.AggregateVersion, Is.EqualTo(faulted.AggregateVersion));
        Assert.That(stored.ProjectedPosition, Is.EqualTo(faulted.ProjectedPosition));
    }

    [Test]
    public async Task HandleManyAsync_all_faulted_batch_makes_no_write()
    {
        var id1 = new SampleAggregateId(9301);
        var id2 = new SampleAggregateId(9302);
        var c1 = await ProcessEvent(new SampleAggregateCreated(), _ => id1).ConfigureAwait(false);
        var t1 = await ProcessEvent(new SampleAggregateTouched(), _ => id1).ConfigureAwait(false);
        var c2 = await ProcessEvent(new SampleAggregateCreated(), _ => id2).ConfigureAwait(false);
        var t2 = await ProcessEvent(new SampleAggregateTouched(), _ => id2).ConfigureAwait(false);

        await _collection.InsertManyAsync(new[]
        {
            await CreateFaultedReadmodel(id1, c1).ConfigureAwait(false),
            await CreateFaultedReadmodel(id2, c2).ConfigureAwait(false),
        }).ConfigureAwait(false);

        var captured = new List<SimpleTestAtomicReadModel>();
        var wrapper = CreateBatchWrapper(captured);
        var sut = CreateHelper(wrapper);

        var results = (await sut.HandleManyAsync(new[]
        {
            new AtomicReadmodelProjectionItem(t1.GetChunkPosition(), t1, id1),
            new AtomicReadmodelProjectionItem(t2.GetChunkPosition(), t2, id2),
        }).ConfigureAwait(false)).ToList();

        Assert.That(results, Is.Empty);
        await wrapper.DidNotReceiveWithAnyArgs().UpsertBatchAsync(default, default, default).ConfigureAwait(false);
    }

    #endregion

    #region ProcessUntilAsync

    private static (LiveAtomicReadModelProcessor sut, IPersistence persistence) CreateLiveProcessor(IAtomicReadModelFactory factory)
    {
        var persistence = Substitute.For<IPersistence>();
        var sut = new LiveAtomicReadModelProcessor(factory, Substitute.For<ICommitEnhancer>(), persistence);
        return (sut, persistence);
    }

    [Test]
    public async Task ProcessUntilAsync_faulted_readmodel_is_returned_unchanged_without_reading()
    {
        var id = new SampleAggregateId(9401);
        var created = await ProcessEvent(new SampleAggregateCreated(), _ => id).ConfigureAwait(false);
        var faulted = await CreateFaultedReadmodel(id, created).ConfigureAwait(false);
        var version = faulted.AggregateVersion;
        var position = faulted.ProjectedPosition;

        var (sut, persistence) = CreateLiveProcessor(_container.Resolve<IAtomicReadModelFactory>());
        var changesetEvaluatorCalled = false;
        var readmodelEvaluatorCalled = false;

        var result = await sut.ProcessUntilAsync(
            id.AsString(),
            faulted,
            (_, _, _) => { changesetEvaluatorCalled = true; return Task.FromResult(true); },
            (_, _) => { readmodelEvaluatorCalled = true; return Task.FromResult(true); }).ConfigureAwait(false);

        Assert.That(result, Is.SameAs(faulted));
        Assert.That(result.AggregateVersion, Is.EqualTo(version));
        Assert.That(result.ProjectedPosition, Is.EqualTo(position));
        Assert.That(changesetEvaluatorCalled, Is.False);
        Assert.That(readmodelEvaluatorCalled, Is.False);
        await persistence.DidNotReceiveWithAnyArgs().ReadForwardAsync(default, default, default, default, default, default).ConfigureAwait(false);
    }

    [Test]
    public async Task ProcessUntilAsync_faulted_readmodel_with_version_zero_returns_default()
    {
        var id = new SampleAggregateId(9402);
        var faulted = new SimpleTestAtomicReadModel(id);
        faulted.MarkAsFaulted(0);

        var (sut, persistence) = CreateLiveProcessor(_container.Resolve<IAtomicReadModelFactory>());

        var result = await sut.ProcessUntilAsync(
            id.AsString(),
            faulted,
            (_, _, _) => Task.FromResult(true),
            null).ConfigureAwait(false);

        Assert.That(result, Is.Null);
        await persistence.DidNotReceiveWithAnyArgs().ReadForwardAsync(default, default, default, default, default, default).ConfigureAwait(false);
    }

    [Test]
    public async Task ProcessUntilAsync_faulted_readmodel_honors_cancellation()
    {
        var id = new SampleAggregateId(9403);
        var created = await ProcessEvent(new SampleAggregateCreated(), _ => id).ConfigureAwait(false);
        var faulted = await CreateFaultedReadmodel(id, created).ConfigureAwait(false);

        var (sut, persistence) = CreateLiveProcessor(_container.Resolve<IAtomicReadModelFactory>());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.CatchAsync<OperationCanceledException>(async () => await sut.ProcessUntilAsync(
            id.AsString(),
            faulted,
            (_, _, _) => Task.FromResult(true),
            null,
            cts.Token).ConfigureAwait(false));
        await persistence.DidNotReceiveWithAnyArgs().ReadForwardAsync(default, default, default, default, default, default).ConfigureAwait(false);
    }

    #endregion
}
