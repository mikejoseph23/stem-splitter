using System.Buffers.Binary;
using System.Text;

// Just enough of Python's pickle protocol 2 to read a torch.save state dict: builds plain values, never imports or
// runs anything. Globals stay names; a REDUCE of torch._utils._rebuild_tensor_v2 becomes a TensorRef, of
// collections.OrderedDict a dictionary, and of anything else an opaque node. Unknown opcodes throw.
sealed record Global(string Module, string Name);
sealed record Reduced(object Callable, object?[] Args);
sealed record TensorRef(string StorageKey, string StorageType, long Offset, long[] Shape, long[] Stride);

static class MiniUnpickler
{
    public static object? Load(byte[] data)
    {
        var stack = new List<object?>();
        var marks = new Stack<int>();
        var memo = new Dictionary<long, object?>();
        int p = 0;

        object?[] PopMark()
        {
            int m = marks.Pop();
            var items = stack.GetRange(m, stack.Count - m).ToArray();
            stack.RemoveRange(m, stack.Count - m);
            return items;
        }
        object? Pop() { var v = stack[^1]; stack.RemoveAt(stack.Count - 1); return v; }
        string Line() { int e = Array.IndexOf(data, (byte)'\n', p); var s = Encoding.ASCII.GetString(data, p, e - p); p = e + 1; return s; }

        while (true)
        {
            byte op = data[p++];
            switch (op)
            {
                case 0x80: p++; break;                                         // PROTO
                case 0x7d: stack.Add(new Dictionary<object, object?>()); break; // EMPTY_DICT
                case 0x5d: stack.Add(new List<object?>()); break;             // EMPTY_LIST
                case 0x29: stack.Add(Array.Empty<object?>()); break;          // EMPTY_TUPLE
                case 0x28: marks.Push(stack.Count); break;                    // MARK
                case 0x71: memo[data[p++]] = stack[^1]; break;                // BINPUT
                case 0x72: memo[BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p))] = stack[^1]; p += 4; break; // LONG_BINPUT
                case 0x68: stack.Add(memo[data[p++]]); break;                 // BINGET
                case 0x6a: stack.Add(memo[BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p))]); p += 4; break; // LONG_BINGET
                case 0x58:                                                     // BINUNICODE
                {
                    int n = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p)); p += 4;
                    stack.Add(Encoding.UTF8.GetString(data, p, n)); p += n; break;
                }
                case 0x4b: stack.Add((long)data[p++]); break;                 // BININT1
                case 0x4d: stack.Add((long)BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p))); p += 2; break; // BININT2
                case 0x4a: stack.Add((long)BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p))); p += 4; break;  // BININT
                case 0x47: stack.Add(BinaryPrimitives.ReadDoubleBigEndian(data.AsSpan(p))); p += 8; break;          // BINFLOAT
                case 0x43:                                                     // SHORT_BINBYTES
                {
                    int n = data[p++]; stack.Add(data.AsSpan(p, n).ToArray()); p += n; break;
                }
                case 0x4e: stack.Add(null); break;                            // NONE
                case 0x88: stack.Add(true); break;                            // NEWTRUE
                case 0x89: stack.Add(false); break;                           // NEWFALSE
                case 0x85: stack.Add(new[] { Pop() }); break;                 // TUPLE1
                case 0x86: { var b = Pop(); var a = Pop(); stack.Add(new[] { a, b }); break; }               // TUPLE2
                case 0x87: { var c = Pop(); var b = Pop(); var a = Pop(); stack.Add(new[] { a, b, c }); break; } // TUPLE3
                case 0x74: stack.Add(PopMark()); break;                       // TUPLE
                case 0x61: { var v = Pop(); ((List<object?>)stack[^1]!).Add(v); break; } // APPEND
                case 0x65: { var items = PopMark(); ((List<object?>)stack[^1]!).AddRange(items); break; } // APPENDS
                case 0x75:                                                     // SETITEMS
                {
                    var items = PopMark();
                    var d = (Dictionary<object, object?>)stack[^1]!;
                    for (int i = 0; i < items.Length; i += 2) d[items[i]!] = items[i + 1];
                    break;
                }
                case 0x73: { var v = Pop(); var k = Pop(); ((Dictionary<object, object?>)stack[^1]!)[k!] = v; break; } // SETITEM
                case 0x63: stack.Add(new Global(Line(), Line())); break;      // GLOBAL
                case 0x51:                                                     // BINPERSID
                {
                    // torch: ('storage', <storage type global>, key, location, numel)
                    var pid = (object?[])Pop()!;
                    stack.Add(new TensorRef((string)pid[2]!, ((Global)pid[1]!).Name, 0, [], []));
                    break;
                }
                case 0x52:                                                     // REDUCE
                {
                    var args = (object?[])Pop()!;
                    var fn = Pop()!;
                    stack.Add(fn switch
                    {
                        Global { Module: "torch._utils", Name: "_rebuild_tensor_v2" } =>
                            ((TensorRef)args[0]!) with { Offset = (long)args[1]!, Shape = Longs(args[2]), Stride = Longs(args[3]) },
                        Global { Module: "collections", Name: "OrderedDict" } => new Dictionary<object, object?>(),
                        _ => new Reduced(fn, args),
                    });
                    break;
                }
                case 0x62: Pop(); break;                                       // BUILD: state of an opaque object, dropped
                case 0x2e: return Pop();                                       // STOP
                default: throw new InvalidDataException($"pickle opcode 0x{op:x2} at {p - 1} is not supported");
            }
        }
    }

    static long[] Longs(object? tuple) => ((object?[])tuple!).Select(o => (long)o!).ToArray();
}
