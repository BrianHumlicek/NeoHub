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

using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.Serialization;

namespace DSC.TLink.ITv2.Messages
{
    // The ITv2 virtual-keypad family (0x0F00–0x0F04) lets an integration present a software keypad:
    // open a keypad session, send key presses, and receive the panel's LCD text, cursor position and
    // LED states. On the CrossFire/victor server every message in this family is sent/received with
    // IsAppSequence = false, i.e. with NO CommandSequence byte, so these records are IMessageData (even
    // the outbound control) rather than CommandMessageBase.
    //
    // Enum-valued fields (KeypadMode, Key, LedNumber, LED/cursor status) are kept as raw bytes here:
    // the server backs them with large device-specific enumerations that are not reproduced, and the
    // byte value is what travels on the wire. Layouts are derived from the server reference classes
    // (VirtualKeypadControlMessage, KeyPressedMessage, LcdUpdateNotificationMessage,
    // LcdCursorNotificationMessage, LedStatusNotificationMessage) and are not yet verified against a
    // live capture.

    /// <summary>
    /// Virtual Keypad Control (0x0F00): opens/sets a virtual keypad session for a partition.
    /// Wire: [CompactInteger PartitionNumber][CompactInteger KeypadNumber][KeypadMode:1 byte].
    /// </summary>
    [ITv2Command(ITv2Command.VirtualKeypad_Control)]
    public record VirtualKeypadControl : IMessageData
    {
        [CompactInteger]
        public int PartitionNumber { get; init; }
        [CompactInteger]
        public int KeypadNumber { get; init; }
        public byte KeypadMode { get; init; }
    }

    /// <summary>
    /// Key Pressed (0x0F01): a key event. Outbound it injects a key; as a notification it reports a
    /// key the panel/keypad registered.
    /// Wire: [CompactInteger PartitionNumber][CompactInteger KeypadNumber][Key:1 byte].
    /// </summary>
    [ITv2Command(ITv2Command.VirtualKeypad_Notification_Key_Pressed)]
    public record NotificationKeyPressed : IMessageData
    {
        [CompactInteger]
        public int PartitionNumber { get; init; }
        [CompactInteger]
        public int KeypadNumber { get; init; }
        public byte Key { get; init; }
    }

    /// <summary>
    /// LCD Update notification (0x0F02): the text the panel wants shown on the keypad LCD.
    /// Wire: [CompactInteger PartitionNumber][CompactInteger KeypadNumber]
    ///       [len:1][DisplayType:len][LineNumber:1][ColumnNumber:1][DataLength:1][DataFormat:1]
    ///       [Data:DataLength bytes].
    /// Data is the trailing remainder; its length is also given by <see cref="DataLength"/>.
    /// </summary>
    [ITv2Command(ITv2Command.VirtualKeypad_Notification_LCD_Update)]
    public record NotificationLcdUpdate : IMessageData
    {
        [CompactInteger]
        public int PartitionNumber { get; init; }
        [CompactInteger]
        public int KeypadNumber { get; init; }
        [LeadingLengthArray(lengthBytes: 1)]
        public byte[] DisplayType { get; init; } = Array.Empty<byte>();
        public byte LineNumber { get; init; }
        public byte ColumnNumber { get; init; }
        public byte DataLength { get; init; }
        public byte DataFormat { get; init; }
        public byte[] Data { get; init; } = Array.Empty<byte>();
    }

    /// <summary>
    /// LCD Cursor notification (0x0F03): where the cursor sits and its style.
    /// Wire: [CompactInteger PartitionNumber][CompactInteger KeypadNumber][CursorType:1][LineNumber:1][ColumnNumber:1].
    /// </summary>
    [ITv2Command(ITv2Command.VirtualKeypad_Notification_LCD_Cursor)]
    public record NotificationLcdCursor : IMessageData
    {
        [CompactInteger]
        public int PartitionNumber { get; init; }
        [CompactInteger]
        public int KeypadNumber { get; init; }
        public byte CursorType { get; init; }
        public byte LineNumber { get; init; }
        public byte ColumnNumber { get; init; }
    }

    /// <summary>
    /// LED Status notification (0x0F04): a keypad LED's state.
    /// Wire: [CompactInteger PartitionNumber][CompactInteger KeypadNumber][LedNumber:1][Status:1].
    /// </summary>
    [ITv2Command(ITv2Command.VirtualKeypad_Notification_LED_Status)]
    public record NotificationLedStatus : IMessageData
    {
        [CompactInteger]
        public int PartitionNumber { get; init; }
        [CompactInteger]
        public int KeypadNumber { get; init; }
        public byte LedNumber { get; init; }
        public byte Status { get; init; }
    }
}
