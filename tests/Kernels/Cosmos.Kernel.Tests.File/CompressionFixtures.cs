namespace Cosmos.Kernel.Tests.File;

// global:: because a plain "System" binds to Cosmos.Kernel.System from
// inside this namespace.
using global::System;
using global::System.Collections.Generic;

/// <summary>
/// Compressed inputs for the System.IO.Compression cells, made on the host by
/// Python's zlib module (<c>zlib.compressobj(9, zlib.DEFLATED, wbits, 9)</c>,
/// with wbits -15 for raw DEFLATE, 15 for zlib and 31 for gzip), so the data
/// does not come from the code under test. Only the compressed bytes are
/// embedded: <see cref="Payload"/> rebuilds what they decode to by the rule
/// the host used.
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

    private static readonly string[] s_words = ["cosmos", "kernel", "deflate", "inflate", "window", "huffman", "stream", "block"];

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

    private static void AddWord(List<byte> bytes, string word)
    {
        bytes.Add((byte)' ');
        for (int i = 0; i < word.Length; i++)
        {
            bytes.Add((byte)word[i]);
        }
    }
}
