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
using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace APIServer.Database
{
    [Table("UserPasskeys")]
    public class DbUserPasskey
    {
        public long Id { get; set; }

        public long DbUserId { get; set; }

        public DbUser DbUser { get; set; }

        [Required]
        public byte[] CredentialId { get; set; }

        [Required]
        public byte[] PublicKey { get; set; }

        public string RelyingPartyId { get; set; }

        public long SignCount { get; set; }

        public bool BackupEligible { get; set; }

        public bool BackupState { get; set; }

        public string[] Transports { get; set; }

        public Guid? Aaguid { get; set; }

        public string Name { get; set; }

        public DateTime CreatedUtc { get; set; }

        public DateTime? LastUsedUtc { get; set; }
    }
}
