namespace Cosmos.Kernel.Tests.File;

// global:: because a plain "System" binds to Cosmos.Kernel.System from
// inside this namespace.
using global::System;
using global::System.Collections.Generic;

/// <summary>
/// Compressed inputs for the System.IO.Compression cells, made on the host by
/// Python's zlib module (<c>zlib.compressobj(9, zlib.DEFLATED, wbits, 9)</c>,
/// with wbits -15 for raw DEFLATE, 15 for zlib and 31 for gzip), by its
/// zipfile module for the zip archive and by the Brotli encoder of the
/// host's .NET (System.IO.Compression.Native, set up through
/// <c>BrotliEncoderSetParameter</c>), so the data does not come from the code
/// under test. Only these inputs are embedded: <see cref="Payload"/> and
/// <see cref="Prose"/> rebuild what they decode to by the rules the host
/// used.
/// </summary>
internal static class CompressionFixtures
{
    /// <summary>Lines of the first payload: 36,753 bytes, more than the 32 KiB
    /// DEFLATE window, so the decoder's window wraps.</summary>
    internal const int FirstLines = 1500;

    /// <summary>The second gzip member: 375 lines, 9,187 bytes.</summary>
    internal const int SecondLines = 375;
    internal const int SecondSalt = 3;

    /// <summary>The first payload as raw DEFLATE (670 bytes).</summary>
    internal const string RawBase64 =
        "7ddNThsBEEThvU/hI1TP/xyHgFEQYEtAxPUTCWwpUb99Fm9p2diUqkbqLzneX95fL+/Hp/Pjy93H6fvlIXV8Pr2dTy/X979e" +
        "HTIcH05fn/z56/Hx9e58/Hw6P1w+Dxlv33H9xPVvpu/PHH+8XO6fbz8x//MVt88vx/ePt9Pd6/VfuP7C+v0Ff717yEYZ9j5D" +
        "hTJUUYYa2gw1Qoaa+gw1txlqoQyBHgp7GLCHse9hoh5m6GHpe1gpwwYZduwh2EP1PQzUwwg9TH0PM2T4U1CfAbcU3FL6LYW2" +
        "FNhS+i0Ft7RChg0z7NhD+h6Kehigh7HvYaIeZnimF8yAW0q/pdCWAltKv6XQlkJbWjHDhhn2vodQDwU9DH0PI/UwQQ8zPtML" +
        "Zui3FNpSYEvptxTaUmBL4S2tmGHrM+zUQ6CH6nsYqIcRepiwhxmf6aXPQFsKbCn9lkJbCmwpuKXwltY+w0YZdughfQ9FPQzQ" +
        "w4g9TNjD3D/TC2WALaXfUmhLgS0FtxTcUmBLK2XYIMPe90B3a8HdWni3Ft6t1d+tRXdr0d3abym0pcCWglsKbin9loJbWiHD" +
        "1mfYqQe4Wwvv1sK7tfq7tehuLbhbC+5WDaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0kAbSQBpIA2kgDaSBNJAG0kAa" +
        "SANpIA2kgTSQBtJAGkgDaSANpIE0kAbSQBpIA2kgDaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0kAbSQBpIA2kgDaSB" +
        "NJAG0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0kAbSQBpIA2kgDaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0kAbSQBpI" +
        "A2kgDaSBNJAG0kAaSANpIA30/xjoNw==";

    /// <summary>The first payload as a zlib stream (676 bytes).</summary>
    internal const string ZLibBase64 =
        "eNrt101OGwEQROG9T+EjVM//HIeAURBgS0DE9RMJbClRv30Wb2nZ2JSqRuovOd5f3l8v78en8+PL3cfp++UhdXw+vZ1PL9f3" +
        "v14dMhwfTl+f/Pnr8fH17nz8fDo/XD4PGW/fcf3E9W+m788cf7xc7p9vPzH/8xW3zy/H94+3093r9V+4/sL6/QV/vXvIRhn2" +
        "PkOFMlRRhhraDDVChpr6DDW3GWqhDIEeCnsYsIex72GiHmboYel7WCnDBhl27CHYQ/U9DNTDCD1MfQ8zZPhTUJ8BtxTcUvot" +
        "hbYU2FL6LQW3tEKGDTPs2EP6Hop6GKCHse9hoh5meKYXzIBbSr+l0JYCW0q/pdCWQltaMcOGGfa+h1APBT0MfQ8j9TBBDzM+" +
        "0wtm6LcU2lJgS+m3FNpSYEvhLa2YYesz7NRDoIfqexiohxF6mLCHGZ/ppc9AWwpsKf2WQlsKbCm4pfCW1j7DRhl26CF9D0U9" +
        "DNDDiD1M2MPcP9MLZYAtpd9SaEuBLQW3FNxSYEsrZdggw973QHdrwd1aeLcW3q3V361Fd2vR3dpvKbSlwJaCWwpuKf2Wglta" +
        "IcPWZ9ipB7hbC+/Wwru1+ru16G4tuFsL7lYNpIE0kAbSQBpIA2kgDaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0kAbS" +
        "QBpIA2kgDaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0kAbSQBpIA2kgDaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSAN" +
        "pIE0kAbSQBpIA2kgDaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0kAbSQBpIA2kgDaSBNJAG0kAaSANpIA2kgTSQBtJA" +
        "GkgDaSANpIE0kAbSQBpIA2kgDfT/GOg3W1c7uw==";

    /// <summary>The first payload then the second as two gzip members
    /// (1,186 bytes), the shape <c>cat a.gz b.gz</c> gives.</summary>
    internal const string GZipTwoMembersBase64 =
        "H4sIAAAAAAACA+3XTU4bARBE4b1P4SNUz/8ch4BREGBLQMT1EwlsKVG/fRZvadnYlKpG6i853l/eXy/vx6fz48vdx+n75SF1" +
        "fD69nU8v1/e/Xh0yHB9OX5/8+evx8fXufPx8Oj9cPg8Zb99x/cT1b6bvzxx/vFzun28/Mf/zFbfPL8f3j7fT3ev1X7j+wvr9" +
        "BX+9e8hGGfY+Q4UyVFGGGtoMNUKGmvoMNbcZaqEMgR4Kexiwh7HvYaIeZuhh6XtYKcMGGXbsIdhD9T0M1MMIPUx9DzNk+FNQ" +
        "nwG3FNxS+i2FthTYUvotBbe0QoYNM+zYQ/oeinoYoIex72GiHmZ4phfMgFtKv6XQlgJbSr+l0JZCW1oxw4YZ9r6HUA8FPQx9" +
        "DyP1MEEPMz7TC2botxTaUmBL6bcU2lJgS+EtrZhh6zPs1EOgh+p7GKiHEXqYsIcZn+mlz0BbCmwp/ZZCWwpsKbil8JbWPsNG" +
        "GXboIX0PRT0M0MOIPUzYw9w/0wtlgC2l31JoS4EtBbcU3FJgSytl2CDD3vdAd2vB3Vp4txberdXfrUV3a9Hd2m8ptKXAloJb" +
        "Cm4p/ZaCW1ohw9Zn2KkHuFsL79bCu7X6u7Xobi24WwvuVg2kgTSQBtJAGkgDaSANpIE0kAbSQBpIA2kgDaSBNJAG0kAaSANp" +
        "IA2kgTSQBtJAGkgDaSANpIE0kAbSQBpIA2kgDaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0kAbSQBpIA2kgDaSBNJAG" +
        "0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0kAbSQBpIA2kgDaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0kAbSQBpIA2kg" +
        "DaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSAN9P8Y6DfvNtVnkY8AAB+LCAAAAAAAAgPtl1FqwkAURf9dRZZw32QmmVmOrZGK" +
        "moBa3H4LNgHhnQUU3qckjl7OGbhX6k7z8bJ/TN39cZv21/XjTtY9T/NheW4vvD7ulLqv7+Pxup+7z+V+Xe7dx2X5PO/Ur0es" +
        "j9cv5Ncb3WF6HbT9RHk7YXt/6M7TbZ4u6x/4O3/cDnh7vFPFDA0ymPwMZpDBEmSw3s1g2c1gBTLYgBlEHAw4JOLQE4fscyg+" +
        "h4E4jJihUoYGHEQcjDgkn0Pvc8jEoVCGX0KQAVwSuSRySb5L8l0SuSR2aaQMFTI04iDiYD6H5HPoiUNGDoXu9AAZyCWRS/Jd" +
        "ku+SyCWhS0KXRshQKUMjDvI5mM8hEYceOWTiUOBOD5SBXJLvknyXRC4JXRK5JHJppAyVMjSfg3wORhwScuiJQwYOhe70QBl8" +
        "l+S7JHJJ6JLIJYFLQpdGylD9DM3nIOJgyCERhx44ZOJQ6E4PfgbfJZFLQpdELglcErkkdGn0M1Q/QyMO2FuNeqtBbzXqrUa9" +
        "1fzeatBbySWhSyKXBC6JXBK5JHBp9DNUytCQA/VWg95q1FuNeqv5vdX83mrYW2MDxQaKDRQbKDZQbKDYQLGBYgPFBooNFBso" +
        "NlBsoNhAsYFiA8UGig0UGyg2UGyg/7eBfgDZE7Ke4yMAAA==";

    /// <summary>Lines of the zip archive's stored entry: 101 bytes.</summary>
    internal const int ZipStoredLines = 4;

    /// <summary>A zip archive (989 bytes) of two entries, each with the
    /// CRC-32 zlib computed for it: <c>stored.txt</c>, the first
    /// <see cref="ZipStoredLines"/> lines of the first payload kept as they
    /// are, then <c>deflated.txt</c>, the whole first payload deflated.</summary>
    internal const string ZipBase64 =
        "UEsDBBQAAAAAAAAAml1ohu7SZQAAAGUAAAAKAAAAc3RvcmVkLnR4dDAwIGNvc21vcyBpbmZsYXRlIGNvc21vcwowMSBrZXJuZWwg" +
        "Y29zbW9zIGtlcm5lbAowMiBkZWZsYXRlIGh1ZmZtYW4gd2luZG93CjAzIGluZmxhdGUgZGVmbGF0ZSBrZXJuZWwKUEsDBBQAAAAI" +
        "AAAAml3vNtVnngIAAJGPAAAMAAAAZGVmbGF0ZWQudHh07ddNThsBEEThvU/hI1TP/xyHgFEQYEtAxPUTCWwpUb99Fm9p2diUqkbq" +
        "LzneX95fL+/Hp/Pjy93H6fvlIXV8Pr2dTy/X979eHTIcH05fn/z56/Hx9e58/Hw6P1w+Dxlv33H9xPVvpu/PHH+8XO6fbz8x//MV" +
        "t88vx/ePt9Pd6/VfuP7C+v0Ff717yEYZ9j5DhTJUUYYa2gw1Qoaa+gw1txlqoQyBHgp7GLCHse9hoh5m6GHpe1gpwwYZduwh2EP1" +
        "PQzUwwg9TH0PM2T4U1CfAbcU3FL6LYW2FNhS+i0Ft7RChg0z7NhD+h6Kehigh7HvYaIeZnimF8yAW0q/pdCWAltKv6XQlkJbWjHD" +
        "hhn2vodQDwU9DH0PI/UwQQ8zPtMLZui3FNpSYEvptxTaUmBL4S2tmGHrM+zUQ6CH6nsYqIcRepiwhxmf6aXPQFsKbCn9lkJbCmwp" +
        "uKXwltY+w0YZdughfQ9FPQzQw4g9TNjD3D/TC2WALaXfUmhLgS0FtxTcUmBLK2XYIMPe90B3a8HdWni3Ft6t1d+tRXdr0d3abym0" +
        "pcCWglsKbin9loJbWiHD1mfYqQe4Wwvv1sK7tfq7tehuLbhbC+5WDaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0kAbSQBpI" +
        "A2kgDaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0kAbSQBpIA2kgDaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0kAbS" +
        "QBpIA2kgDaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0kAbSQBpIA2kgDaSBNJAG0kAaSANpIA2kgTSQBtJAGkgDaSANpIE0" +
        "kAbSQBpIA2kgDaSBNJAG0kAaSANpIA30/xjoN1BLAQIUAxQAAAAAAAAAml1ohu7SZQAAAGUAAAAKAAAAAAAAAAAAAACkAQAAAABz" +
        "dG9yZWQudHh0UEsBAhQDFAAAAAgAAACaXe821WeeAgAAkY8AAAwAAAAAAAAAAAAAAKQBjQAAAGRlZmxhdGVkLnR4dFBLBQYAAAAA" +
        "AgACAHIAAABVAwAAAAA=";

    /// <summary>Words of the prose payload: 22,454 bytes.</summary>
    internal const int ProseWords = 2500;

    /// <summary>The prose payload as a Brotli stream in font mode at quality
    /// 11 (4,249 bytes), the settings WOFF2 tools use. 78 of its words come
    /// from the static dictionary, 61 of them through a transform.</summary>
    internal const string BrotliProseBase64 =
        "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";

    /// <summary>The first payload, a metadata block, then the second
    /// payload, as one Brotli stream in font mode at quality 5 with a 4 KiB
    /// window (568 bytes). The encoder flushes after the first payload, codes
    /// distances with NPOSTFIX 1 and NDIRECT 12, and the decoder's window
    /// wraps eleven times.</summary>
    internal const string BrotliTwoPartsBase64 =
        "QUA+QiYQ+eunP6OekDO7+35OEjjSpuVISso/39+zB4CWnY3YvKB5lidS481casKHGQUfWD+U27hFwZKeTRUWRAwG8Se0+/vzen/a" +
        "97XJ/bQ/Dmw/5991/qpzeTiI9jhdz1//z+frdt22+0G2b3Lz71WvLd2l/7sev3hvoy1jm78N32f4VXx1sPLDTpJ0NooZrNmeHEDC" +
        "RMxkoQJ9ZiSmLNpJZi1GMGer2Itj7YwMgBAAQ6Yt2rMUDcZsFivYjzlYAyAEgCBs2jq9iwSdjWIGK9mPOViAEABCQGzCkh1k1mIE" +
        "M1nJfsDBEgJACAYCkxbsWYoGI5nJmu2HHKwAEIJhCDRlnd5FgiYjmbNV7B/5si5ACIYBGDJhyf5ETBMkRfHfSA/g/zEAVgFjb3Nt" +
        "b3MhPoJMUIbufFN1MqD+OxEAMpaP1ianOrs5aV9FvcT/VMZlfEmGzUkQK7EolGx+dAG5Fl+3bvfd+yBVkGv16+T+BXnYgPen3WvX" +
        "8Z/n6fXol//r3K/+Nm/u6986P1lXkKQ8bMBGUwlJGsnp17/VCFeQpDxswEZTCUkaySmcCl2w6s3qlWbSSE7hNFLt7BGCAAACoSGX" +
        "7KoglWbSSE7hNNJ4JgQBAIRhyKBLVjNpJKdwGmk8k9IgAIAwCIIG3eNVT07hNNJ4JqVZvQIAhEEIBg24xzvJqCY9g95J36Rz3g8g" +
        "DEIgDBhwyY4yqUHPpHfSd975pcq6hUEIBCHAoIv2p5BQKBCI9cd0APj/AQ==";

    /// <summary>A bit of <see cref="BrotliProseBase64"/> that the host's
    /// decoder rejects as invalid data when flipped.</summary>
    internal const int BrotliInvalidByte = 2124;
    internal const byte BrotliInvalidMask = 0x04;

    private static readonly string[] s_words = ["cosmos", "kernel", "deflate", "inflate", "window", "huffman", "stream", "block"];

    private static readonly string[] s_proseWords =
    [
        "the", "of", "and", "information", "people", "between", "government", "university",
        "development", "available", "community", "together", "something", "important", "however", "according",
    ];

    private static readonly string[] s_proseMarks = [" ", " ", " ", ", ", ". ", "\n"];

    /// <summary>
    /// Rebuilds a payload: line <c>i</c> is <c>i % 17</c> on two digits and
    /// three words picked from <c>i</c> and <paramref name="salt"/>, so the
    /// text repeats at distances up to a few kilobytes.
    /// </summary>
    internal static byte[] Payload(int lines, int salt)
    {
        List<byte> bytes = new(lines * 32);
        for (int i = 0; i < lines; i++)
        {
            int tag = i % 17;
            bytes.Add((byte)('0' + (tag / 10)));
            bytes.Add((byte)('0' + (tag % 10)));
            AddWord(bytes, s_words[(i + salt) % s_words.Length]);
            AddWord(bytes, s_words[((i * 5) + 3 + salt) % s_words.Length]);
            AddWord(bytes, s_words[((i * i) + salt) % s_words.Length]);
            bytes.Add((byte)'\n');
        }

        return bytes.ToArray();
    }

    /// <summary>
    /// Rebuilds the prose payload: <paramref name="count"/> common English
    /// words drawn by a linear congruential generator, each lowercase,
    /// capitalized or in capitals, then a space, a punctuation mark or a
    /// line break.
    /// </summary>
    internal static byte[] Prose(int count)
    {
        List<byte> bytes = new(count * 10);
        uint state = 2026;
        for (int i = 0; i < count; i++)
        {
            state = (state * 1103515245) + 12345;
            uint pick = state >> 16;
            string word = s_proseWords[pick % 16];
            uint form = (pick >> 4) % 6;
            for (int k = 0; k < word.Length; k++)
            {
                bool upper = form == 1 || (form == 0 && k == 0);
                bytes.Add((byte)(upper ? word[k] - ('a' - 'A') : word[k]));
            }

            string mark = s_proseMarks[(pick >> 8) % 6];
            for (int k = 0; k < mark.Length; k++)
            {
                bytes.Add((byte)mark[k]);
            }
        }

        return bytes.ToArray();
    }

    private static void AddWord(List<byte> bytes, string word)
    {
        bytes.Add((byte)' ');
        for (int i = 0; i < word.Length; i++)
        {
            bytes.Add((byte)word[i]);
        }
    }
}
