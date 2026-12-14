// DSC TLink - a communications library for DSC Powerseries NEO alarm panels
// Copyright (C) 2024 Brian Humlicek
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

namespace DSC.TLink.ITv2.Firmware
{
    /// <summary>
    /// Progress report for a firmware push, raised once per data block sent.
    /// </summary>
    /// <param name="BytesSent">Image bytes transferred so far.</param>
    /// <param name="TotalBytes">Total image size being transferred.</param>
    /// <param name="BlocksSent">Number of data packets acknowledged so far.</param>
    public readonly record struct FirmwarePushProgress(long BytesSent, long TotalBytes, int BlocksSent)
    {
        /// <summary>Fraction complete in the range 0.0 to 1.0.</summary>
        public double Fraction => TotalBytes == 0 ? 1.0 : (double)BytesSent / TotalBytes;
    }
}
