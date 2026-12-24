// Changed 2026-12-21 for 2WinScada H1 (SCD-516, 6.11.0-h1.3): single-owner socket retirement.
// SPDX-License-Identifier: LGPL-3.0-or-later
namespace S7CommPlusDriver
{
    internal sealed class SocketS7Transport : IS7Transport
    {
        private readonly MsgSocket _socket = new MsgSocket();

        /// <summary>Whether the owned socket reports an active connection.</summary>
        public bool Connected => _socket.Connected;

        /// <inheritdoc />
        public int Connect(string address, int port, int connectTimeoutMilliseconds, int receiveTimeoutMilliseconds, int sendTimeoutMilliseconds)
        {
            _socket.ConnectTimeout = connectTimeoutMilliseconds;
            _socket.ReadTimeout = receiveTimeoutMilliseconds;
            _socket.WriteTimeout = sendTimeoutMilliseconds;
            return _socket.Connect(address, port);
        }

        /// <summary>
        /// Applies request-phase deadlines to the current socket after its shorter connection-phase deadlines are no longer needed.
        /// </summary>
        /// <param name="receiveTimeoutMilliseconds">Maximum wait for a socket receive.</param>
        /// <param name="sendTimeoutMilliseconds">Maximum wait for a socket send.</param>
        public void SetTimeouts(int receiveTimeoutMilliseconds, int sendTimeoutMilliseconds)
        {
            _socket.ReadTimeout = receiveTimeoutMilliseconds;
            _socket.WriteTimeout = sendTimeoutMilliseconds;
        }

        /// <inheritdoc />
        public int Send(byte[] buffer)
        {
            return _socket.Send(buffer, buffer.Length);
        }

        /// <inheritdoc />
        public int Send(byte[] buffer, int size)
        {
            return _socket.Send(buffer, size);
        }

        /// <inheritdoc />
        public int Receive(byte[] buffer, int start, int size)
        {
            return _socket.Receive(buffer, start, size);
        }

        /// <inheritdoc />
        public int Close()
        {
            _socket.Close();
            return 0;
        }

        /// <summary>Immediately closes the owned socket without waiting on pending socket data.</summary>
        /// <returns>The socket close result.</returns>
        internal int Abort()
        {
            _socket.Close(abort: true);
            return 0;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Close();
        }
    }
}
