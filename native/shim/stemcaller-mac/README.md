# libstemcaller (macOS, the local API's caller check)

Flat C ABI (`cl_*`) for `StemSplitter.Platform`'s `MacCallerCheck`: which process holds the other end of a loopback connection, and what the running code's signature says. The rule is in `docs/local-api.md`, "Who may call"; the decisions are in C#.

```bash
native/shim/stemcaller-mac/build.sh          # libstemcaller.dylib into StemSplitter.Platform/runtimes/<rid>/native/
```

| Call | Notes |
|---|---|
| `cl_owners` | The processes of this account holding the client's socket, from `libproc`. More than one is a refusal: a program could open the connection and hand it to a genuine one. It only sees ordinary sockets. |
| `cl_token` | The process's audit token. It changes when the process id is used again or the process runs another program. |
| `cl_check` | `SecCodeCheckValidity` on the running process named by the token, then its signature flags, status word and the entitlements that let foreign code in. |

`CL_ABI` in the C file and `MacCallerNative.AbiVersion` go up together.
