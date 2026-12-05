# Third-party notices

RestlessMoon includes or builds on the following work. Many thanks to their authors.

## Included in builds

### BouncyCastle.Cryptography (C#), version 2.4.0

- Used for: generating the ProtoSSL-compatible certificate (`src/RestlessMoon.ProtoSsl`).
- License: MIT.
- Website: https://www.bouncycastle.org/csharp/

```
Copyright (c) 2000-2024 The Legion of the Bouncy Castle Inc. (https://www.bouncycastle.org).
Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction,
including without limitation the rights to use, copy, modify, merge, publish, distribute,
sub license, and/or sell copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions: The above copyright notice and this
permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT
NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM,
DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT
OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

### .NET and ASP.NET Core runtime

- Used for: running the server. The runtime is not bundled: each kit uses the runtime installed on the host.
- License: MIT. Copyright (c) .NET Foundation and Contributors.
- Website: https://github.com/dotnet

## Research and references (no code copied)

- **Bug_OldProtoSSL**, by Aim4kill: https://github.com/Aim4kill/Bug_OldProtoSSL
  - It documents the signature-check flaw in old EA ProtoSSL versions.
  - RestlessMoon's certificate generator (`src/RestlessMoon.ProtoSsl/BypassCertificate.cs`) is an independent
    implementation of that technique.
- **Ghidra** (National Security Agency, Apache-2.0) was used to study how the game's network code behaves.
  - No decompiled game code is included in this repository. The documentation describes findings in our own words.
