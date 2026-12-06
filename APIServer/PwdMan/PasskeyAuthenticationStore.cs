/*
    Myna API Server
    Copyright (C) 2020-2026 Niels Stockfleth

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
using Fido2NetLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace APIServer.PwdMan
{
    public class PasskeyAuthenticationStore(TimeProvider timeProvider)
    {
        private const int MaxPending = 4096;
        private const int MaxPendingPerIp = 20;
        private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
        private readonly Dictionary<string, PendingAuthentication> pending = new();
        private readonly object sync = new();

        public string Add(string ipAddress, AssertionOptions options, string relyingPartyId, string origin)
        {
            lock (sync)
            {
                var now = timeProvider.GetUtcNow();
                foreach (var key in pending.Where(p => p.Value.ExpiresUtc <= now).Select(p => p.Key).ToList())
                {
                    pending.Remove(key);
                }
                if (pending.Count >= MaxPending || pending.Values.Count(p => p.IpAddress == ipAddress) >= MaxPendingPerIp)
                {
                    throw new PasskeyAuthenticationUnavailableException();
                }
                var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                pending.Add(id, new PendingAuthentication(ipAddress, options, relyingPartyId, origin, now.Add(Lifetime)));
                return id;
            }
        }

        public PendingPasskeyAuthentication Take(string id, string origin)
        {
            lock (sync)
            {
                if (!pending.Remove(id, out var entry) || entry.ExpiresUtc <= timeProvider.GetUtcNow() ||
                    !string.Equals(entry.Origin, origin, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidPasskeyAuthenticationException();
                }
                return new PendingPasskeyAuthentication(entry.Options, entry.RelyingPartyId, entry.Origin);
            }
        }

        private sealed record PendingAuthentication(string IpAddress, AssertionOptions Options, string RelyingPartyId,
            string Origin, DateTimeOffset ExpiresUtc);
    }

    public sealed record PendingPasskeyAuthentication(AssertionOptions Options, string RelyingPartyId, string Origin);
}
