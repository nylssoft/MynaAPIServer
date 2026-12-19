/*
    Myna API Server
    Copyright (C) 2026 Niels Stockfleth

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program.  If not, see <http://www.gnu.org/licenses/>.
*/
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace APIServer
{
    public enum GameKind { Chess, Backgammon, Skat }

    public sealed class GameLongPoll
    {
        private const int MaxPerGame = 100;
        private const int MaxPerClient = 10;
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(45);
        private readonly object mutex = new object();
        private readonly Dictionary<GameKind, int> gameCounts = new Dictionary<GameKind, int>();
        private readonly Dictionary<(GameKind Game, IPAddress Address), int> clientCounts = new Dictionary<(GameKind, IPAddress), int>();
        private readonly TimeProvider timeProvider;

        public GameLongPoll(TimeProvider timeProvider)
        {
            this.timeProvider = timeProvider;
        }

        public async Task<IActionResult> PollAsync<T>(HttpContext context, GameKind game, long clientState, Func<T> getState, Func<T, long> getVersion)
        {
            var address = context.Connection.RemoteIpAddress;
            if (address == null)
            {
                return new ObjectResult(new ProblemDetails { Title = "Client address unavailable.", Status = StatusCodes.Status503ServiceUnavailable })
                {
                    StatusCode = StatusCodes.Status503ServiceUnavailable
                };
            }
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            var key = (game, address);
            lock (mutex)
            {
                gameCounts.TryGetValue(game, out var gameCount);
                clientCounts.TryGetValue(key, out var clientCount);
                if (gameCount >= MaxPerGame || clientCount >= MaxPerClient)
                {
                    context.Response.Headers.RetryAfter = "5";
                    return new ObjectResult(new ProblemDetails { Title = "Too many requests.", Status = StatusCodes.Status429TooManyRequests })
                    {
                        StatusCode = StatusCodes.Status429TooManyRequests
                    };
                }
                gameCounts[game] = gameCount + 1;
                clientCounts[key] = clientCount + 1;
            }

            try
            {
                var start = timeProvider.GetTimestamp();
                while (true)
                {
                    context.RequestAborted.ThrowIfCancellationRequested();
                    var state = getState();
                    var remaining = PollTimeout - timeProvider.GetElapsedTime(start);
                    if (getVersion(state) != clientState || remaining <= TimeSpan.Zero)
                    {
                        return new JsonResult(state);
                    }
                    await Task.Delay(remaining < PollInterval ? remaining : PollInterval, timeProvider, context.RequestAborted);
                }
            }
            finally
            {
                lock (mutex)
                {
                    if (--gameCounts[game] == 0) gameCounts.Remove(game);
                    if (--clientCounts[key] == 0) clientCounts.Remove(key);
                }
            }
        }
    }
}
