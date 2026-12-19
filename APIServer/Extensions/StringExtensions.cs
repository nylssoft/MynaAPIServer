/*
    Myna API Server
    Copyright (C) 2025 Niels Stockfleth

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
using APIServer.PwdMan;
using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace APIServer.Extensions
{
    public static class StringExtensions
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static T DeserializeGameState<T>(this string encodedState) where T : class
        {
            if (string.IsNullOrEmpty(encodedState)) throw new MissingParameterException();
            if (encodedState.Length > Limits.MAX_GAME_STATE_ENCODED) throw new InputValueTooLargeException();

            try
            {
                using var source = new MemoryStream(Convert.FromBase64String(encodedState));
                using var zipstream = new GZipStream(source, CompressionMode.Decompress);
                using var dest = new MemoryStream();
                var buffer = new byte[8192];
                int read;
                while ((read = zipstream.Read(buffer, 0, Math.Min(buffer.Length, Limits.MAX_GAME_STATE_DECOMPRESSED + 1 - (int)dest.Length))) > 0)
                {
                    if (dest.Length + read > Limits.MAX_GAME_STATE_DECOMPRESSED) throw new InputValueTooLargeException();
                    dest.Write(buffer, 0, read);
                }
                var json = StrictUtf8.GetString(dest.GetBuffer(), 0, (int)dest.Length);
                return JsonSerializer.Deserialize<T>(json) ?? throw new InvalidParameterException();
            }
            catch (FormatException)
            {
                throw new InvalidParameterException();
            }
            catch (InvalidDataException)
            {
                throw new InvalidParameterException();
            }
            catch (DecoderFallbackException)
            {
                throw new InvalidParameterException();
            }
            catch (JsonException)
            {
                throw new InvalidParameterException();
            }
        }

        public static string Compress(this string value)
        {
            if (Encoding.UTF8.GetByteCount(value) > Limits.MAX_GAME_STATE_DECOMPRESSED) throw new InputValueTooLargeException();
            using var dest = new MemoryStream();
            using (var zipstream = new GZipStream(dest, CompressionMode.Compress, leaveOpen: true))
            using (var source = new MemoryStream(Encoding.UTF8.GetBytes(value)))
            {
                source.CopyTo(zipstream);
            }
            var encodedState = Convert.ToBase64String(dest.ToArray());
            if (encodedState.Length > Limits.MAX_GAME_STATE_ENCODED) throw new InputValueTooLargeException();
            return encodedState;
        }
    }
}
