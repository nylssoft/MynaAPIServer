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
using System.Text;

namespace APIServer.PwdMan
{
    public class PasskeyRegistrationStore(TimeProvider timeProvider)
    {
        private const int MaxPendingRegistrations = 4096;
        private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
        private readonly Dictionary<string, PendingRegistration> pending = new();
        private readonly object sync = new();

        public string Add(long userId, string token, CredentialCreateOptions options, string relyingPartyId, string origin)
        {
            lock (sync)
            {
                var now = timeProvider.GetUtcNow();
                foreach (var key in pending.Where(p => p.Value.ExpiresUtc <= now).Select(p => p.Key).ToList())
                {
                    pending.Remove(key);
                }
                if (pending.Count >= MaxPendingRegistrations)
                {
                    throw new PasskeyRegistrationUnavailableException();
                }
                var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                pending.Add(id, new PendingRegistration(userId, HashToken(token), options, relyingPartyId, origin, now.Add(Lifetime)));
                return id;
            }
        }

        public PendingPasskeyRegistration Take(string id, long userId, string token, string origin)
        {
            lock (sync)
            {
                if (!pending.TryGetValue(id, out var entry) || entry.UserId != userId ||
                    !CryptographicOperations.FixedTimeEquals(entry.TokenHash, HashToken(token)) ||
                    !string.Equals(entry.Origin, origin, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidPasskeyRegistrationException();
                }
                pending.Remove(id);
                if (entry.ExpiresUtc <= timeProvider.GetUtcNow())
                {
                    throw new InvalidPasskeyRegistrationException();
                }
                return new PendingPasskeyRegistration(entry.Options, entry.RelyingPartyId, entry.Origin);
            }
        }

        private static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

        private sealed record PendingRegistration(long UserId, byte[] TokenHash, CredentialCreateOptions Options,
            string RelyingPartyId, string Origin, DateTimeOffset ExpiresUtc);
    }

    public sealed record PendingPasskeyRegistration(CredentialCreateOptions Options, string RelyingPartyId, string Origin);
}
