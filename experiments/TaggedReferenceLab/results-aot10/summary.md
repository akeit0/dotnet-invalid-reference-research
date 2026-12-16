# Tagged-reference lab: raw run summary

- generated: 2026-12-13 19:18:43 +09:00
- runtime: .NET 10.0.14
- process: X64, Microsoft Windows 10.0.26300

| case | expected | exit | observed | key output |
| --- | --- | --- | --- | --- |
| `info` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>static_address=0x00007FF791B2C720<br>tagged_static=0x80007FF791B2C720<br>probe_via_untagged=5A<br>real_object_generation=0<br>heap_probe_min=0x000001C517001848 |
| `roundtrip` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>probe=5A |
| `static-root-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>before=0x80007FF791B2C720<br>after=0x80007FF791B2C720<br>same=True |
| `static-root-synthetic` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>before=0x8000000123456780<br>after=0x8000000123456780<br>same=True |
| `local-root-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>before=0x80007FF791B2C720<br>after=0x80007FF791B2C720<br>same=True |
| `local-root-synthetic` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>before=0x8000000123456780<br>after=0x8000000123456780<br>same=True |
| `heap-field-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>before=0x80007FF791B2C720<br>after=0x80007FF791B2C720<br>same=True |
| `heap-field-synthetic` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>before=0x8000000123456780<br>after=0x8000000123456780<br>same=True |
| `heap-field-small` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>value_1=0x0000000000000001<br>value_FF=0x00000000000000FF<br>value_FFF=0x0000000000000FFF<br>value_3FFF=0x0000000000003FFF<br>value_4000=0x0000000000004000 |
| `array-store-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>element_0=0x80007FF791B2C720 |
| `array-raw-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>element_0=0x80007FF791B2C720<br>element_1=0x0000000000004000<br>element_2=0x8000000123456780<br>element_3_is_null=True |
| `list-store-tagged` | crash | `0xC0000409` | terminated | GC server=False latency=Batch<br>stderr: Process terminated. Access Violation: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. The application will be terminated since this platform does not support throwing an AccessViolationException.<br>stderr: at System.RuntimeExceptionHelpers.FailFast(String, Exception, String, RhFailFastReason, IntPtr, IntPtr) + 0x137 |
| `list-raw-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>element_0=0x80007FF791B2C720<br>element_1=0x0000000000004000 |
| `struct-field-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>after=0x80007FF791B2C720<br>same=True |
| `struct-array-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>element_0=0x80007FF791B2C720<br>element_1=0x0000000000004000 |
| `boxed-struct-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>after=0x80007FF791B2C720<br>same=True |
| `real-child-control` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>weak_alive=True<br>before=0x0000026C4A4103E0<br>after=0x0000026C4C808410<br>moved=True |
| `weak-holder-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>holder_alive=False |
| `weak-handle-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>target=0x80007FF791B2C720 |
| `weakref-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>alive=True<br>target=0x80007FF791B2C720 |
| `strong-handle-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>target=0x80007FF791B2C720<br>same=True |
| `pinned-handle-tagged` | crash | `0xC0000409` | terminated | GC server=False latency=Batch<br>stderr: Process terminated. Access Violation: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. The application will be terminated since this platform does not support throwing an AccessViolationException.<br>stderr: at System.RuntimeExceptionHelpers.FailFast(String, Exception, String, RhFailFastReason, IntPtr, IntPtr) + 0x137 |
| `getgeneration-values` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>generation_0000000000000000=ArgumentNullException<br>generation_0000000000000001=2147483647<br>generation_00000000000000FF=2147483647<br>generation_0000000000000FFF=2147483647<br>generation_0000000000003FFF=2147483647 |
| `gettype-tagged` | crash | `0xC0000409` | terminated | GC server=False latency=Batch<br>stderr: Process terminated. Access Violation: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. The application will be terminated since this platform does not support throwing an AccessViolationException.<br>stderr: at System.RuntimeExceptionHelpers.FailFast(String, Exception, String, RhFailFastReason, IntPtr, IntPtr) + 0x137 |
| `hash-tagged` | crash | `0xC0000409` | terminated | GC server=False latency=Batch<br>stderr: Process terminated. Access Violation: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. The application will be terminated since this platform does not support throwing an AccessViolationException.<br>stderr: at System.RuntimeExceptionHelpers.FailFast(String, Exception, String, RhFailFastReason, IntPtr, IntPtr) + 0x137 |
| `tostring-tagged` | crash | `0xC0000409` | terminated | GC server=False latency=Batch<br>stderr: Process terminated. Access Violation: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. The application will be terminated since this platform does not support throwing an AccessViolationException.<br>stderr: at System.RuntimeExceptionHelpers.FailFast(String, Exception, String, RhFailFastReason, IntPtr, IntPtr) + 0x137 |
| `is-string-tagged` | crash | `0xC0000409` | terminated | GC server=False latency=Batch<br>stderr: Process terminated. Access Violation: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. The application will be terminated since this platform does not support throwing an AccessViolationException.<br>stderr: at System.RuntimeExceptionHelpers.FailFast(String, Exception, String, RhFailFastReason, IntPtr, IntPtr) + 0x137 |
| `valuetype-equals` | crash | `0xC0000409` | terminated | GC server=False latency=Batch<br>stderr: Process terminated. Access Violation: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. The application will be terminated since this platform does not support throwing an AccessViolationException.<br>stderr: at System.RuntimeExceptionHelpers.FailFast(String, Exception, String, RhFailFastReason, IntPtr, IntPtr) + 0x137 |
| `array-copy-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>element_0=0x80007FF791B2C720<br>element_1=0x0000000000004000<br>element_2_not_null=True |
| `write-barrier-workstation` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>child_alive_after_gen0=True<br>tagged_after_gen0=0x80007FF791B2C720<br>tagged_after_full=0x80007FF791B2C720 |
| `write-barrier-server` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>child_alive_after_gen0=True<br>tagged_after_gen0=0x80007FF791B2C720<br>tagged_after_full=0x80007FF791B2C720 |
| `finalizer-tagged` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>finalized_count=1<br>alive=False |
| `suppress-finalize-tagged` | crash | `0xC0000005` | terminated | GC server=False latency=Batch |
| `conditional-weak-table-tagged` | crash | `0xC0000409` | terminated | GC server=False latency=Batch<br>stderr: Process terminated. Access Violation: Attempted to read or write protected memory. This is often an indication that other memory is corrupt. The application will be terminated since this platform does not support throwing an AccessViolationException.<br>stderr: at System.RuntimeExceptionHelpers.FailFast(String, Exception, String, RhFailFastReason, IntPtr, IntPtr) + 0x137 |
| `heap-verify-control` | survive | `0x00000000` | survived | GC server=False latency=Batch<br>child_alive=True |
| `heap-verify-tagged` | crash | `0xC0000005` | terminated | GC server=False latency=Batch |
| `heap-verify-small` | crash | `0xC0000005` | terminated | GC server=False latency=Batch |
| `heap-verify-array-tagged` | crash | `0xC0000005` | terminated | GC server=False latency=Batch |

`terminated` means the child process ended without printing a `STATUS` line, normally because an access violation or another fatal runtime error killed it.
