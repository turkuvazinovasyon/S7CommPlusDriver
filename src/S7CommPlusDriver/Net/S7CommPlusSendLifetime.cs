// Added 2026-12-21 for the 2WinScada H1 build (SCD-516, 6.11.0-h1.3).
// SPDX-License-Identifier: LGPL-3.0-or-later
using System;
using System.Threading;
using System.Threading.Tasks;

namespace S7CommPlusDriver
{
    /// <summary>Owns irreversible send admission and its completion witness across a client's connections.</summary>
    internal sealed class S7CommPlusSendLifetime
    {
        private readonly TaskCompletionSource<bool> _closedAndDrained = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _closed;
        private int _closeSucceeded;
        private int _activeSends;

        /// <summary>Whether the owner has permanently stopped admitting sends.</summary>
        internal bool IsClosed => Volatile.Read(ref _closed) != 0;

        /// <summary>Completion of both successful socket close and retirement of already admitted sends.</summary>
        internal Task ClosedAndDrained => _closedAndDrained.Task;

        /// <summary>Stops send admission without taking any send or operation lock.</summary>
        /// <returns>Whether the caller owns the one abort attempt.</returns>
        internal bool BeginClose() => Interlocked.Exchange(ref _closed, 1) == 0;

        /// <summary>Reserves one synchronous transport send and checks again for a concurrent abort.</summary>
        /// <returns>Whether this send is admitted and must call <see cref="EndSend"/>.</returns>
        internal bool TryBeginSend()
        {
            if (IsClosed)
                return false;
            Interlocked.Increment(ref _activeSends);
            if (!IsClosed)
                return true;
            EndSend();
            return false;
        }

        /// <summary>Retires one previously admitted transport send.</summary>
        internal void EndSend()
        {
            if (Interlocked.Decrement(ref _activeSends) == 0)
                TryPublishClose();
        }

        /// <summary>Publishes the socket close outcome without joining any synchronous sender.</summary>
        /// <param name="error">The close failure, if any.</param>
        internal void EndClose(Exception error)
        {
            if (error != null)
            {
                if (_closedAndDrained.TrySetException(error))
                    _ = _closedAndDrained.Task.Exception;
                return;
            }

            // A full fence is required: this store must be visible before the sender counter is read, pairing with the
            // full fence of the send counter's decrement. A plain volatile store could let both sides miss each other
            // and leave the retirement witness unpublished.
            Interlocked.Exchange(ref _closeSucceeded, 1);
            TryPublishClose();
        }

        /// <summary>Publishes success only after a successful close and retirement of admitted sends.</summary>
        private void TryPublishClose()
        {
            if (Volatile.Read(ref _closeSucceeded) != 0 && Volatile.Read(ref _activeSends) == 0)
                _closedAndDrained.TrySetResult(true);
        }
    }
}
