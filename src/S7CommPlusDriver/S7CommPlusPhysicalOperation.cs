// Added 2026-12-21 for the 2WinScada H1 build (SCD-516, 6.11.0-h1.3).
// SPDX-License-Identifier: LGPL-3.0-or-later
using System;
using System.Threading;
using System.Threading.Tasks;

namespace S7CommPlusDriver
{
    /// <summary>Positive evidence that an operation has retired and its client can no longer send.</summary>
    public enum S7CommPlusPhysicalQuiescence
    {
        /// <summary>The inner operation returned and transport send admission is permanently closed.</summary>
        Quiesced = 1
    }

    /// <summary>Separates a session-bound request's deadline from its actual physical completion.</summary>
    /// <typeparam name="T">The functional result of the request.</typeparam>
    public sealed class S7CommPlusPhysicalOperation<T>
    {
        private readonly TaskCompletionSource<T> _result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _worker = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lazy<Task<S7CommPlusPhysicalQuiescence>> _quiescence;
        private readonly PhysicalOperationBytes _bytes = new PhysicalOperationBytes();

        /// <summary>Creates an observation for one invocation on this client.</summary>
        /// <param name="transportClosed">Completion of the client's permanent transport shutdown.</param>
        internal S7CommPlusPhysicalOperation(Task transportClosed)
        {
            _quiescence = new Lazy<Task<S7CommPlusPhysicalQuiescence>>(() => ObserveQuiescenceAsync(transportClosed));
        }

        /// <summary>Gets the functional outcome, subject to the caller's deadline and cancellation.</summary>
        public Task<T> Result => _result.Task;

        /// <summary>Gets the inner worker's outcome for orphan tracking. It can finish after <see cref="Result"/>.</summary>
        public Task WorkerCompletion => _worker.Task;

        /// <summary>
        /// Gets a positive witness only after the inner worker returns and permanent shutdown succeeds.
        /// This stays pending while the client remains usable. A shutdown fault carries no witness.
        /// </summary>
        public Task<S7CommPlusPhysicalQuiescence> PhysicalQuiescence => _quiescence.Value;

        /// <summary>Gets the number of wire bytes passed to transport Send by this invocation, including bytes of failed sends.</summary>
        /// <remarks>A live zero can change until the worker is done or physical send admission is closed and drained.</remarks>
        public long BytesHandedToTransport => _bytes.Count;

        /// <summary>Gets the byte counter installed for the synchronous worker.</summary>
        internal PhysicalOperationBytes Bytes => _bytes;

        /// <summary>Publishes a functional result to the caller.</summary>
        /// <param name="result">The completed operation's result.</param>
        internal void SetResult(T result) => _result.TrySetResult(result);

        /// <summary>Publishes a functional failure to the caller.</summary>
        /// <param name="error">The failure observed at the caller's boundary.</param>
        internal void SetResultError(Exception error)
        {
            if (error is OperationCanceledException canceled)
                _result.TrySetCanceled(canceled.CancellationToken);
            else if (_result.TrySetException(error))
                _ = _result.Task.Exception;
        }

        /// <summary>Publishes the outcome of the inner work, or local admission when no worker was started.</summary>
        /// <param name="error">A worker or admission failure, if any.</param>
        internal void SetWorkerCompletion(Exception error)
        {
            if (error == null)
                _worker.TrySetResult(true);
            else if (error is OperationCanceledException canceled)
                _worker.TrySetCanceled(canceled.CancellationToken);
            else if (_worker.TrySetException(error))
                _ = _worker.Task.Exception;
        }

        /// <summary>Combines physical worker retirement with the permanent transport close witness.</summary>
        /// <param name="transportClosed">The client's successful shutdown or shutdown failure.</param>
        /// <returns>Positive physical completion when both conditions have occurred.</returns>
        private async Task<S7CommPlusPhysicalQuiescence> ObserveQuiescenceAsync(Task transportClosed)
        {
            try
            {
                await WorkerCompletion.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The failure is available separately on WorkerCompletion. Retirement alone proves no transport state.
            }

            await transportClosed.ConfigureAwait(false);
            return S7CommPlusPhysicalQuiescence.Quiesced;
        }
    }

    /// <summary>Counts bytes at the synchronous transport boundary of one observed operation.</summary>
    internal sealed class PhysicalOperationBytes
    {
        /// <summary>The observation installed on the synchronous protocol worker for its transport calls.</summary>
        [ThreadStatic]
        internal static PhysicalOperationBytes Current;
        private long _count;

        /// <summary>The caller-visible number of bytes handed to transport.</summary>
        internal long Count => Interlocked.Read(ref _count);

        /// <summary>Records bytes just before handing them to transport Send.</summary>
        /// <param name="count">The attempted send length including transport framing.</param>
        internal void Add(int count) => Interlocked.Add(ref _count, count);
    }
}
