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
    public sealed class PasskeyRelyingPartyConfiguration
    {
        public string RelyingPartyId { get; set; } = "";
        public string RelyingPartyName { get; set; } = "";
        public string[] Origins { get; set; } = [];
    }

    public sealed record ResolvedPasskeyRelyingParty(string RelyingPartyId, string Origin, Fido2 Fido);

    public class PasskeyFidoFactory(IConfiguration configuration, ILogger<PasskeyFidoFactory> logger)
    {
        public ResolvedPasskeyRelyingParty Create(string origin, bool registration)
        {
            var configuredParties = configuration.GetSection("PwdMan:Passkeys:RelyingParties")
                .Get<PasskeyRelyingPartyConfiguration[]>() ?? [];
            if (configuredParties.Length == 0)
            {
                var section = configuration.GetSection("PwdMan:Passkeys");
                configuredParties =
                [
                    new PasskeyRelyingPartyConfiguration
                    {
                        RelyingPartyId = section["RelyingPartyId"] ?? "",
                        RelyingPartyName = section["RelyingPartyName"] ?? "",
                        Origins = section.GetSection("Origins").Get<string[]>() ?? []
                    }
                ];
            }

            var normalizedOrigin = NormalizeOrigin(origin, registration);
            var validatedParties = configuredParties.Select(party => ValidateConfiguration(party, registration)).ToArray();
            if (validatedParties.SelectMany(party => party.Origins).Distinct(StringComparer.OrdinalIgnoreCase).Count() !=
                validatedParties.Sum(party => party.Origins.Length))
            {
                ThrowUnavailable(registration);
            }
            var matches = validatedParties.Where(party => party.Origins.Contains(normalizedOrigin, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1)
            {
                ThrowUnavailable(registration);
            }

            var selected = matches[0];
            var fido = new Fido2(new Fido2Configuration
            {
                RPID = selected.RelyingPartyId,
                RPName = selected.RelyingPartyName,
                Origins = new HashSet<string>(selected.Origins, StringComparer.OrdinalIgnoreCase),
                ChallengeSize = 32,
                Timeout = 300000
            });
            return new ResolvedPasskeyRelyingParty(selected.RelyingPartyId, normalizedOrigin, fido);
        }

        public string GetLegacyRelyingPartyId()
        {
            var relyingParties = configuration.GetSection("PwdMan:Passkeys:RelyingParties")
                .Get<PasskeyRelyingPartyConfiguration[]>();
            var relyingPartyId = relyingParties?.FirstOrDefault()?.RelyingPartyId;
            if (string.IsNullOrWhiteSpace(relyingPartyId))
            {
                var section = configuration.GetSection("PwdMan:Passkeys");
                relyingPartyId = section["RelyingPartyId"];
            }
            return !string.IsNullOrWhiteSpace(relyingPartyId) && Uri.CheckHostName(relyingPartyId) == UriHostNameType.Dns
                ? relyingPartyId : null;
        }

        private PasskeyRelyingPartyConfiguration ValidateConfiguration(PasskeyRelyingPartyConfiguration party, bool registration)
        {
            if (party == null || string.IsNullOrWhiteSpace(party.RelyingPartyId) || Uri.CheckHostName(party.RelyingPartyId) != UriHostNameType.Dns ||
                string.IsNullOrWhiteSpace(party.RelyingPartyName) || party.Origins == null || party.Origins.Length == 0)
            {
                ThrowUnavailable(registration);
            }
            var origins = party.Origins.Select(origin => NormalizeOrigin(origin, registration)).ToArray();
            if (origins.Distinct(StringComparer.OrdinalIgnoreCase).Count() != origins.Length ||
                origins.Any(origin => !IsValidOrigin(origin, party.RelyingPartyId)))
            {
                ThrowUnavailable(registration);
            }
            party.Origins = origins;
            return party;
        }

        private void ThrowUnavailable(bool registration)
        {
            logger.LogWarning("Passkeys are unavailable: PwdMan:Passkeys configuration or request origin is missing or invalid.");
            if (registration) throw new PasskeyRegistrationUnavailableException();
            throw new PasskeyAuthenticationUnavailableException();
        }

        private string NormalizeOrigin(string origin, bool registration)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
                !string.IsNullOrEmpty(uri.UserInfo) || uri.AbsolutePath != "/" ||
                !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
                uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)))
            {
                ThrowUnavailable(registration);
            }
            return uri.GetLeftPart(UriPartial.Authority);
        }

        private static bool IsValidOrigin(string origin, string rpId)
        {
            var uri = new Uri(origin);
            var hostMatches = uri.Host.Equals(rpId, StringComparison.OrdinalIgnoreCase) ||
                uri.Host.EndsWith("." + rpId, StringComparison.OrdinalIgnoreCase);
            return hostMatches && (uri.Scheme == Uri.UriSchemeHttps ||
                (uri.Scheme == Uri.UriSchemeHttp && uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)));
        }
    }
}
