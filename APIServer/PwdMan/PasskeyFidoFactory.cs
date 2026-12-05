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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;

namespace APIServer.PwdMan
{
    public class PasskeyFidoFactory(IConfiguration configuration, ILogger<PasskeyFidoFactory> logger)
    {
        public Fido2 Create(bool registration)
        {
            var section = configuration.GetSection("PwdMan:Passkeys");
            var rpId = section["RelyingPartyId"];
            var rpName = section["RelyingPartyName"];
            var origins = section.GetSection("Origins").Get<string[]>();
            if (string.IsNullOrWhiteSpace(rpId) || Uri.CheckHostName(rpId) != UriHostNameType.Dns ||
                string.IsNullOrWhiteSpace(rpName) || origins == null || origins.Length == 0 ||
                origins.Any(origin => !IsValidOrigin(origin, rpId)))
            {
                logger.LogWarning("Passkeys are unavailable: PwdMan:Passkeys configuration is missing or invalid.");
                if (registration) throw new PasskeyRegistrationUnavailableException();
                throw new PasskeyAuthenticationUnavailableException();
            }
            return new Fido2(new Fido2Configuration
            {
                RPID = rpId,
                RPName = rpName,
                Origins = new HashSet<string>(origins, StringComparer.OrdinalIgnoreCase),
                ChallengeSize = 32,
                Timeout = 300000
            });
        }

        private static bool IsValidOrigin(string origin, string rpId)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
                !string.IsNullOrEmpty(uri.UserInfo) || uri.AbsolutePath != "/" ||
                !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            {
                return false;
            }
            var hostMatches = uri.Host.Equals(rpId, StringComparison.OrdinalIgnoreCase) ||
                uri.Host.EndsWith("." + rpId, StringComparison.OrdinalIgnoreCase);
            return hostMatches && (uri.Scheme == Uri.UriSchemeHttps ||
                (uri.Scheme == Uri.UriSchemeHttp && uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)));
        }
    }
}
