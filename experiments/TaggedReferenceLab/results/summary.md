# Tagged-reference lab: raw run summary

- generated: 2026-12-13 19:24:21 +09:00
- runtime: .NET 10.0.14
- process: X64, Microsoft Windows 10.0.26300

| case | expected | exit | observed | key output |
| --- | --- | --- | --- | --- |
| `info` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>static_address=0x00007FFEB44FB0E4<br>tagged_static=0x80007FFEB44FB0E4<br>probe_via_untagged=5A<br>real_object_generation=0<br>heap_probe_min=0x000001E8CD402020 |
| `roundtrip` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>probe=5A |
| `static-root-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>before=0x80007FFEB44DB0E4<br>after=0x80007FFEB44DB0E4<br>same=True |
| `static-root-synthetic` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>before=0x8000000123456780<br>after=0x8000000123456780<br>same=True |
| `local-root-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>before=0x80007FFEB44DB0E4<br>after=0x80007FFEB44DB0E4<br>same=True |
| `local-root-synthetic` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>before=0x8000000123456780<br>after=0x8000000123456780<br>same=True |
| `heap-field-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>before=0x80007FFEB44EB0E4<br>after=0x80007FFEB44EB0E4<br>same=True |
| `heap-field-synthetic` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>before=0x8000000123456780<br>after=0x8000000123456780<br>same=True |
| `heap-field-small` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>value_1=0x0000000000000001<br>value_FF=0x00000000000000FF<br>value_FFF=0x0000000000000FFF<br>value_3FFF=0x0000000000003FFF<br>value_4000=0x0000000000004000 |
| `array-store-tagged` | crash | `0xC0000005` | terminated | GC server=False latency=Batch<br>stderr: Fatal error.<br>stderr: System.AccessViolationException: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. |
| `array-raw-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>element_0=0x80007FFEB44FB0E4<br>element_1=0x0000000000004000<br>element_2=0x8000000123456780<br>element_3_is_null=True |
| `list-store-tagged` | crash | `0xC0000005` | terminated | GC server=False latency=Batch<br>stderr: Fatal error.<br>stderr: System.AccessViolationException: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. |
| `list-raw-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>element_0=0x80007FFEB44FB0E4<br>element_1=0x0000000000004000 |
| `struct-field-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>after=0x80007FFEB44DB0E4<br>same=True |
| `struct-array-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>element_0=0x80007FFEB44FB0E4<br>element_1=0x0000000000004000 |
| `boxed-struct-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>after=0x80007FFEB44EB0E4<br>same=True |
| `real-child-control` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>weak_alive=True<br>before=0x00000234CB4A5390<br>after=0x00000234CD8458A8<br>moved=True |
| `weak-holder-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>holder_alive=False |
| `weak-handle-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>target=0x80007FFEB44EB0E4 |
| `weakref-tagged` | crash | `0xC0000005` | terminated | GC server=False latency=Batch<br>stderr: Fatal error.<br>stderr: System.AccessViolationException: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. |
| `strong-handle-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>target=0x80007FFEB44DB0E4<br>same=True |
| `pinned-handle-tagged` | crash | `0xC0000005` | terminated | GC server=False latency=Batch<br>stderr: Fatal error.<br>stderr: System.AccessViolationException: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. |
| `getgeneration-values` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>generation_0000000000000000=ArgumentNullException<br>generation_0000000000000001=2147483647<br>generation_00000000000000FF=2147483647<br>generation_0000000000000FFF=2147483647<br>generation_0000000000003FFF=2147483647 |
| `gettype-tagged` | crash | `0xC0000005` | terminated | GC server=False latency=Batch<br>stderr: Fatal error.<br>stderr: System.AccessViolationException: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. |
| `hash-tagged` | crash | `0xC0000005` | terminated | GC server=False latency=Batch<br>stderr: Fatal error.<br>stderr: Internal CLR error. (0x80131506) |
| `tostring-tagged` | crash | `0xC0000005` | terminated | GC server=False latency=Batch<br>stderr: Fatal error.<br>stderr: System.AccessViolationException: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. |
| `is-string-tagged` | crash | `0xC0000005` | terminated | GC server=False latency=Batch<br>stderr: Fatal error.<br>stderr: System.AccessViolationException: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. |
| `valuetype-equals` | crash | `0xC0000005` | terminated | GC server=False latency=Batch<br>stderr: Fatal error.<br>stderr: System.AccessViolationException: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. |
| `array-copy-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>element_0=0x80007FFEB44FB0E4<br>element_1=0x0000000000004000<br>element_2_not_null=True |
| `write-barrier-workstation` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>child_alive_after_gen0=True<br>tagged_after_gen0=0x80007FFEB44EB0E4<br>tagged_after_full=0x80007FFEB44EB0E4 |
| `write-barrier-server` | survive | `0x00000000` | survived | GC server=True latency=Batch<br>child_alive_after_gen0=True<br>tagged_after_gen0=0x80007FFEB44CB0E4<br>tagged_after_full=0x80007FFEB44CB0E4 |
| `finalizer-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>finalized_count=1<br>alive=False |
| `suppress-finalize-tagged` | crash | `0xC0000005` | terminated | GC server=False latency=Batch<br>stderr: Fatal error.<br>stderr: System.AccessViolationException: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. |
| `conditional-weak-table-tagged` | crash | `0xC0000005` | terminated | GC server=False latency=Batch<br>stderr: Fatal error.<br>stderr: Internal CLR error. (0x80131506) |
| `heap-verify-control` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>child_alive=True |
| `heap-verify-tagged` | crash | `0x80131506` | terminated | GC server=False latency=Batch<br>stderr: Fatal error.<br>stderr: Internal CLR error. (0x80131506) |
| `heap-verify-small` | crash | `0x80131506` | terminated | GC server=False latency=Batch<br>stderr: Fatal error.<br>stderr: Internal CLR error. (0x80131506) |
| `heap-verify-array-tagged` | crash | `0x80131506` | terminated | GC server=False latency=Batch<br>stderr: Fatal error.<br>stderr: Internal CLR error. (0x80131506) |

`terminated` means the child process ended without printing a `STATUS` line, normally because an access violation or another fatal runtime error killed it.
