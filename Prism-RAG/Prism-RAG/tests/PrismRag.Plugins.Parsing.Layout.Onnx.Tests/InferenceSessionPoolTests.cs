using System.Text;
using Microsoft.Extensions.Time.Testing;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PrismRag.Plugins.Parsing.Layout.Onnx.Tests;

/// <summary>
/// The smallest ONNX model there is, written byte by byte: one Identity node from a float input of one value to an output.
/// No tool is needed to make it, and it loads in a few milliseconds.
/// </summary>
internal static class TinyModel
{
    public static byte[] Identity()
    {
        var dimension = Message(1, Varint(1, 1));
        var shape = Message(2, dimension);
        var tensor = Message(1, [.. Varint(1, 1), .. shape]);
        var type = Message(2, tensor);
        byte[] ValueInfo(int field, string name) => Message(field, [.. Text(1, name), .. type]);
        var node = Message(1, [.. Text(1, "x"), .. Text(2, "y"), .. Text(4, "Identity")]);
        var graph = Message(7, [.. node, .. Text(2, "g"), .. ValueInfo(11, "x"), .. ValueInfo(12, "y")]);
        var opset = Message(8, Varint(2, 13));
        return [.. Varint(1, 8), .. opset, .. graph];
    }

    private static byte[] Varint(int field, long value) => [.. Key(field, 0), .. Number((ulong)value)];

    private static byte[] Text(int field, string value) => Message(field, Encoding.UTF8.GetBytes(value));

    private static byte[] Message(int field, byte[] content) => [.. Key(field, 2), .. Number((ulong)content.Length), .. content];

    private static byte[] Key(int field, int wireType) => Number((ulong)((field << 3) | wireType));

    private static byte[] Number(ulong value)
    {
        var bytes = new List<byte>();
        do
        {
            var next = (byte)(value & 0x7F);
            value >>= 7;
            bytes.Add(value == 0 ? next : (byte)(next | 0x80));
        }
        while (value != 0);

        return [.. bytes];
    }
}

[Trait("Category", "Component")]
public sealed class InferenceSessionPoolTests
{
    private readonly FakeTimeProvider _time = new();

    private sealed class Session : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    [Fact]
    public async Task A_session__is_opened_on_first_use_only__and_reused()
    {
        var opened = new List<Session>();
        using var pool = new InferenceSessionPool<Session>(() => { var session = new Session(); opened.Add(session); return session; }, 2, TimeSpan.FromMinutes(10), _time);

        pool.Loaded.Should().Be(0, "nothing is loaded before it is needed");
        using (await pool.LeaseAsync(TestContext.Current.CancellationToken))
        {
            pool.Loaded.Should().Be(1);
        }

        using (await pool.LeaseAsync(TestContext.Current.CancellationToken))
        {
        }

        opened.Should().ContainSingle();
    }

    [Fact]
    public async Task No_more_sessions_run_than_the_pool_has()
    {
        using var pool = new InferenceSessionPool<Session>(() => new Session(), 2, TimeSpan.Zero, _time);
        var first = await pool.LeaseAsync(TestContext.Current.CancellationToken);
        var second = await pool.LeaseAsync(TestContext.Current.CancellationToken);

        var third = pool.LeaseAsync(TestContext.Current.CancellationToken).AsTask();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        third.IsCompleted.Should().BeFalse("both sessions are in use");
        first.Dispose();
        first.Dispose();
        using var granted = await third.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        granted.Session.Should().BeSameAs(first.Session);
        pool.Loaded.Should().Be(2);
        second.Dispose();
    }

    [Fact]
    public async Task Idle_sessions__are_released_after_the_idle_time__and_opened_again_on_the_next_use()
    {
        var opened = new List<Session>();
        using var pool = new InferenceSessionPool<Session>(() => { var session = new Session(); opened.Add(session); return session; }, 1, TimeSpan.FromMinutes(4), _time);
        using (await pool.LeaseAsync(TestContext.Current.CancellationToken))
        {
            _time.Advance(TimeSpan.FromMinutes(10));
            pool.Loaded.Should().Be(1, "a session in use is never released");
        }

        _time.Advance(TimeSpan.FromMinutes(2));
        pool.Loaded.Should().Be(1, "the model was used two minutes ago");
        _time.Advance(TimeSpan.FromMinutes(3));

        pool.Loaded.Should().Be(0);
        opened.Single().Disposed.Should().BeTrue();
        using (await pool.LeaseAsync(TestContext.Current.CancellationToken))
        {
            opened.Should().HaveCount(2);
        }
    }

    [Fact]
    public async Task A_session_that_cannot_be_opened__frees_its_slot__and_disposal_releases_what_is_returned_later()
    {
        var fail = true;
        var pool = new InferenceSessionPool<Session>(() => fail ? throw new InvalidOperationException("No model.") : new Session(), 1, TimeSpan.Zero, _time);
        var failed = async () => await pool.LeaseAsync(TestContext.Current.CancellationToken);
        await failed.Should().ThrowAsync<InvalidOperationException>();
        fail = false;

        var held = await pool.LeaseAsync(TestContext.Current.CancellationToken);
        pool.Dispose();
        pool.Dispose();
        held.Dispose();

        ((Session)held.Session).Disposed.Should().BeTrue();
        pool.Loaded.Should().Be(0);
        var after = async () => await pool.LeaseAsync(TestContext.Current.CancellationToken);
        await after.Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public async Task A_real_model__is_opened_and_run_through_the_pool()
    {
        var path = Path.Combine(Path.GetTempPath(), $"prismrag-identity-{Guid.CreateVersion7():N}.onnx");
        await File.WriteAllBytesAsync(path, TinyModel.Identity(), TestContext.Current.CancellationToken);
        try
        {
            using var pool = new InferenceSessionPool<InferenceSession>(() => InferenceSessions.Open(path, 2, useMemoryArena: false), 1, TimeSpan.FromMinutes(1), _time);
            using var lease = await pool.LeaseAsync(TestContext.Current.CancellationToken);
            var input = new DenseTensor<float>(new[] { 4.5f }, [1]);

            using var results = lease.Session.Run([NamedOnnxValue.CreateFromTensor("x", input)]);

            InferenceSessions.Floats(results[0]).ToArray().Should().Equal(4.5f);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
