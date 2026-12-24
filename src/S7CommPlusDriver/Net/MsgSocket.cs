#region License
/******************************************************************************
 * S7CommPlusDriver
 *
 * Based on Snap7 (Sharp7.cs) by Davide Nardella licensed under LGPL
 * Changed 2026-12-21 for 6.11.0-h1.3: stable socket snapshots and permanent close.
 *
 /****************************************************************************/
#endregion

using System;
using System.Net.Sockets;
using System.Threading;

namespace S7CommPlusDriver
{
    //
    class MsgSocket
	{
		private Socket TCPSocket;
		private int _closed;
		private int _ReadTimeout = 2000;
		private int _WriteTimeout = 2000;
		private int _ConnectTimeout = 1000;
		public int LastError = 0;

		public MsgSocket()
		{
		}

		// Socket owns a safe handle and performs its own finalization. This wrapper
		// must not dispose managed objects from the GC finalizer thread.

		/// <summary>Permanently closes this transport socket.</summary>
		/// <param name="abort">Uses an immediate close without waiting for pending socket data.</param>
		public void Close(bool abort = false)
		{
			Interlocked.Exchange(ref _closed, 1);
			var socket = Interlocked.Exchange(ref TCPSocket, null);
			if (abort)
				socket?.Close(0);
			else
				socket?.Dispose();
		}

		/// <summary>Publishes a configured socket only while this wrapper can still connect.</summary>
		/// <returns>The socket to connect, if close has not retired the wrapper.</returns>
		private Socket CreateSocket()
		{
			if (Volatile.Read(ref _closed) != 0)
				return null;

			var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
			{
				NoDelay = true,
				ReceiveTimeout = _ReadTimeout,
				SendTimeout = _WriteTimeout
			};
			Interlocked.Exchange(ref TCPSocket, socket)?.Close(0);
			if (Volatile.Read(ref _closed) == 0)
				return socket;

			Close(abort: true);
			return null;
		}

		private void TCPPing(string Host, int Port)
		{
			// To Ping the PLC an Asynchronous socket is used rather then an ICMP packet.
			// This allows the use also across Internet and Firewalls (obviously the port must be opened)
			LastError = 0;
			Socket PingSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
			try
			{
				IAsyncResult result = PingSocket.BeginConnect(Host, Port, null, null);
				bool success = result.AsyncWaitHandle.WaitOne(_ConnectTimeout, true);

				if (!success)
				{
					LastError = S7Consts.errTCPConnectionFailed;
				}
			}
			catch
			{
				LastError = S7Consts.errTCPConnectionFailed;
			};
			PingSocket.Close();
		}

		/// <summary>Connects the socket published by this transport instance.</summary>
		/// <param name="Host">PLC host.</param>
		/// <param name="Port">PLC TCP port.</param>
		/// <returns>The connection status code.</returns>
		public int Connect(string Host, int Port)
		{
			LastError = 0;
			if (!Connected)
			{
				// TWI: TCPPing rausgenommen, st�rt bei Wireshark Analyse
				//TCPPing(Host, Port);
				if (LastError == 0)
					try
					{
						var socket = CreateSocket();
						if (socket == null)
							return LastError = S7Consts.errTCPNotConnected;
						socket.Connect(Host, Port);
					}
					catch
					{
						LastError = S7Consts.errTCPConnectionFailed;
					}
			}
			return LastError;
		}

		/// <summary>Reads exactly the requested bytes from a stable socket snapshot.</summary>
		/// <param name="Buffer">Receive buffer.</param>
		/// <param name="Start">First destination offset.</param>
		/// <param name="Size">Number of bytes expected.</param>
		/// <returns>The receive status code.</returns>
		public int Receive(byte[] Buffer, int Start, int Size)
		{
			int bytesReadTotal = 0;
			var socket = Volatile.Read(ref TCPSocket);
			if (socket?.Connected != true)
			{
				return LastError = S7Consts.errTCPNotConnected;
			}
			try
			{
				while (bytesReadTotal < Size)
				{
					var bytesRead = socket.Receive(Buffer, Start + bytesReadTotal, Size - bytesReadTotal, SocketFlags.None);
					if (bytesRead == 0)
					{
						Close();
						return LastError = S7Consts.errTCPConnectionReset;
					}
					bytesReadTotal += bytesRead;
				}
			}
			catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
			{
				return LastError = S7Consts.errTCPReceiveTimeout;
			}
			catch
			{
				Close();
				return LastError = S7Consts.errTCPDataReceive;
			}
			return LastError = 0;
		}

		/// <summary>Sends through a stable socket snapshot that can be closed concurrently.</summary>
		/// <param name="Buffer">Buffer containing the bytes to send.</param>
		/// <param name="Size">Number of bytes to send.</param>
		/// <returns>The send status code.</returns>
		public int Send(byte[] Buffer, int Size)
		{
			var socket = Volatile.Read(ref TCPSocket);
			if (socket?.Connected != true)
			{
				return LastError = S7Consts.errTCPNotConnected;
			}
			try
			{
				socket.Send(Buffer, Size, SocketFlags.None);
			}
			catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
			{
				Close();
				return LastError = S7Consts.errTCPSendTimeout;
			}
			catch
			{
				Close();
				return LastError = S7Consts.errTCPDataSend;
			}
			return LastError = 0;
		}

		/// <summary>Whether the stable socket snapshot still reports a connection.</summary>
		public bool Connected => Volatile.Read(ref TCPSocket)?.Connected == true;

		/// <summary>The configured socket read timeout in milliseconds.</summary>
		public int ReadTimeout
		{
			get
			{
				return _ReadTimeout;
			}
			set
			{
				_ReadTimeout = value;
				var socket = Volatile.Read(ref TCPSocket);
				try
				{
					if (socket != null)
						socket.ReceiveTimeout = value;
				}
				catch (ObjectDisposedException) when (Volatile.Read(ref _closed) != 0)
				{
					// A concurrent abort removed the socket after this snapshot.
				}
			}
		}

		/// <summary>The configured socket write timeout in milliseconds.</summary>
		public int WriteTimeout
		{
			get
			{
				return _WriteTimeout;
			}
			set
			{
				_WriteTimeout = value;
				var socket = Volatile.Read(ref TCPSocket);
				try
				{
					if (socket != null)
						socket.SendTimeout = value;
				}
				catch (ObjectDisposedException) when (Volatile.Read(ref _closed) != 0)
				{
					// A concurrent abort removed the socket after this snapshot.
				}
			}

		}
		public int ConnectTimeout
		{
			get
			{
				return _ConnectTimeout;
			}
			set
			{
				_ConnectTimeout = value;
			}
		}
	}
}
