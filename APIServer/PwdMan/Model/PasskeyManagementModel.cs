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

namespace APIServer.PwdMan.Model
{
    public class PasskeyModel
    {
        public long Id { get; set; }

        public string Name { get; set; }

        public string? RelyingPartyId { get; set; }

        public DateTime CreatedUtc { get; set; }

        public DateTime? LastUsedUtc { get; set; }

        public bool BackupEligible { get; set; }

        public bool BackupState { get; set; }
    }

    public class RenamePasskeyModel
    {
        public string Name { get; set; }
    }

    public class RemovePasskeyModel
    {
        public string Password { get; set; }
    }

    public class SecureAccountModel
    {
        public string Password { get; set; }
    }
}
