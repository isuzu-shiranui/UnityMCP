# Framework tích hợp Unity MCP

<!-- mcp-name: dev.shiranui-isuzu/unity-mcp -->

[![Giấy phép: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://opensource.org/licenses/MIT)
![Unity](https://img.shields.io/badge/Unity-2022.3%E2%80%93Unity6-black.svg)
![.NET](https://img.shields.io/badge/.NET-10-purple.svg)
![Sao trên GitHub](https://img.shields.io/github/stars/isuzu-shiranui/UnityMCP?style=social)

[日本語](./README.md) | [English](./README.en.md)

Chính Unity Editor là máy chủ MCP. Không có tiến trình nào khác được khởi chạy. Ứng dụng khách MCP kết nối trực tiếp đến điểm cuối Streamable HTTP do Editor cung cấp tại `http://127.0.0.1:<port>/mcp`.

- **Không cần cài môi trường chạy**: vì không có tiến trình máy chủ riêng, bạn không cần chuẩn bị Node, Python hay môi trường chạy .NET. Công cụ dòng lệnh `isuzu-unity-cli` cũng là tệp thực thi mã máy (chỉ khi cài bằng `dotnet tool` mới cần .NET 10 SDK).
- **Hoạt động hoàn toàn trên máy của bạn**: phía Editor không gửi dữ liệu đo lường (telemetry) và không đi qua dịch vụ đám mây. CLI chỉ liên hệ ra bên ngoài khi `doctor` hoặc `update` kiểm tra phiên bản mới.
- **Mọi yêu cầu đều được xác thực**: máy chủ chỉ lắng nghe trên `127.0.0.1`, và mọi yêu cầu trừ `OPTIONS` đều cần token Bearer. Không có mã của gói trong bản build ứng dụng, kể cả Development Build.
- **MCP và CLI dùng chung một đường xử lý**: CLI gọi cùng các công cụ như ứng dụng khách MCP, qua cùng một đường xử lý. Lệnh chạy thủ công và lệnh gọi từ script cũng vậy.

Dự án đã kiểm tra kết nối với Claude Code, Cursor, Codex, Gemini CLI, VS Code và Claude Desktop. Mỗi công cụ là một phương thức C# tĩnh có thuộc tính `[McpTool]`.

Nếu đây là lần đầu sử dụng, hãy bắt đầu với [Bắt đầu sử dụng Unity MCP](https://unity-mcp.shiranui-isuzu.dev/vi/), hướng dẫn cài đặt có hình minh họa.

## Khác biệt so với cấu hình dùng tiến trình riêng

|  | Unity MCP | Cấu hình thông thường dùng tiến trình riêng |
|---|---|---|
| Máy chủ | Chính Editor, không có tiến trình riêng | Khởi chạy và duy trì một tiến trình máy chủ MCP riêng |
| Xác thực | Mọi yêu cầu cần token Bearer, chỉ `127.0.0.1` | Tùy cấu hình |
| Telemetry / đám mây | Phía Editor không có telemetry, không chuyển tiếp qua đám mây | Có ví dụ bật telemetry mặc định hoặc đi qua đám mây theo mặc định |
| CLI | Cùng đường xử lý và cùng công cụ với MCP | Thường là bản triển khai riêng, hoặc không có |
| Hoàn tác chỉnh sửa | Một lần gọi công cụ tạo/chỉnh sửa là một bước Undo | Khác nhau tùy công cụ |
| Kiểm tra sau khi thay đổi | Một lần `verify`: biên dịch lại, thu thập lỗi, đọc Console (`--test` chạy cả kiểm thử) | Tự ghép các bước |
| Chẩn đoán kết xuất | Giá trị thực tế, thống kê GPU, so sánh ảnh chụp bằng số | Chủ yếu dựa vào ảnh chụp màn hình |
| VRChat | Kho VPM (VCC / ALCOM), không cần Git | Thường chỉ có URL Git |

Cột bên phải mô tả xu hướng chung; từng bản triển khai có thể khác.

## Yêu cầu

- Unity Editor 2022.3 trở lên. Bộ kiểm thử EditMode của dự án được chạy trên Unity 6000.0.35f1. Bộ kiểm thử EditMode cũng đã được xác nhận trên Unity 7 beta 7000.0.0b1 (Windows)
- Git 2.14.0 trở lên, có trong `PATH`. Package Manager của Unity dùng Git để tải gói từ URL Git ([hướng dẫn Unity, tiếng Anh](https://docs.unity3d.com/Manual/upm-git.html)). Cài qua kho VPM bên dưới thì không cần Git
- `com.unity.nuget.newtonsoft-json` 3.2.1. Gói này được tự động cài đặt theo quan hệ phụ thuộc

## Cài đặt

Trong Package Manager của Unity, chọn **Add package from git URL** rồi nhập:

```
https://github.com/isuzu-shiranui/UnityMCP.git?path=jp.shiranui-isuzu.unity-mcp
```

Với VRChat Creator Companion (VCC) hoặc ALCOM, bạn có thể thêm kho VPM `https://unity-mcp.shiranui-isuzu.dev/vpm.json`. Cả hai tải gói dưới dạng zip nên không cần Git. Liên kết thêm kho bằng một lần nhấp và vị trí nút thêm kho trong từng ứng dụng nằm ở phần [VCC và ALCOM](https://unity-mcp.shiranui-isuzu.dev/vi/#vpm-title) của hướng dẫn bắt đầu.

Để chuyển giao diện Unity MCP sang tiếng Việt, mở Preferences > Unity MCP > Settings và chọn **Tiếng Việt** ở mục Language. Tùy chọn này áp dụng cho trang Preferences của Unity MCP; mô tả công cụ và đầu ra CLI vẫn dùng tiếng Anh.

Cài CLI. Cả Windows lẫn macOS / Linux đều được hỗ trợ chính thức; hãy chọn một trong các cách sau:

**Windows (PowerShell, `install.ps1`)**

```powershell
irm https://raw.githubusercontent.com/isuzu-shiranui/UnityMCP/main/install.ps1 | iex
```

**macOS / Linux (`install.sh`)**

```bash
curl -fsSL https://raw.githubusercontent.com/isuzu-shiranui/UnityMCP/main/install.sh | sh
```

**Cài thủ công (Windows / macOS / Linux)**: tải tệp thực thi phù hợp với hệ điều hành (`win-x64`, `osx-arm64`, `osx-x64` hoặc `linux-x64`) từ [GitHub Releases](https://github.com/isuzu-shiranui/UnityMCP/releases) và đối chiếu mã băm với `SHA256SUMS` trong cùng bản phát hành.

Nếu đã cài .NET 10 SDK, bạn có thể dùng `dotnet tool install -g IsuzuUnityCli`.

Sau đó cài skill cho tác nhân AI và đăng ký ứng dụng khách MCP:

```bash
isuzu-unity-cli setup                              # skill cho Claude Code và Codex
isuzu-unity-cli setup --mcp --agent claude-code    # đăng ký ứng dụng khách MCP
```

`--agent` chấp nhận `claude-code`, `claude-desktop`, `codex`, `cursor`, `gemini` hoặc `vscode`. Claude Code lưu cấu hình máy chủ theo đường dẫn dự án Unity, vì vậy hãy khởi chạy Claude Code trong thư mục dự án Unity. Bạn cũng có thể đăng ký ứng dụng khách từ Preferences > Unity MCP trong Editor.

Cấu hình từng ứng dụng khách, gói tiện ích mở rộng cho Claude Desktop và cầu nối stdio được mô tả trong [Kết nối ứng dụng khách MCP (tiếng Anh)](docs/en/mcp-clients.md).

## Các lệnh đầu tiên

Máy chủ khởi chạy khi Editor mở dự án và tạo tệp mô tả kết nối (descriptor). CLI đọc tệp này nên bạn không cần nhập cổng hay token.

```bash
isuzu-unity-cli projects                  # các Editor đang chạy
isuzu-unity-cli tools                     # công cụ do Editor này cung cấp
isuzu-unity-cli call play_mode_status     # gọi một công cụ
isuzu-unity-cli verify                    # biên dịch lại, thu thập lỗi, đọc lỗi Console
```

`verify` gộp việc biên dịch lại và thu thập lỗi sau khi sửa script vào một lần gọi. Thêm `--test` để chạy cả kiểm thử.

Khi mở nhiều Editor, chọn dự án bằng `--project <name>`. Nếu chạy lệnh trong thư mục dự án, CLI sẽ tự chọn. Tất cả lệnh được mô tả trong [tài liệu CLI (tiếng Anh)](docs/en/cli.md).

## Chẩn đoán kết xuất — bằng con số, không phải ảnh chụp màn hình

Thay vì đoán từ ảnh chụp màn hình, bạn có thể tra vấn đề kết xuất bằng các giá trị mà Editor thực sự đang dùng, và bằng con số.

- **Đọc giá trị thực tế**: `render_pipeline_info` trả về render pipeline đang dùng, không gian màu, Graphics API và mức chất lượng, kèm cả pipeline bị ghi đè ở mức chất lượng. `render_camera_info` trả về ma trận view, projection và GPU projection; `shader_info` trả về số pass, thuộc tính, không gian keyword và render queue; `material_read` trả về giá trị hiện tại, keyword đang bật và render queue của material. `shader_errors` thu thập lỗi biên dịch shader.
- **Xem dữ liệu trên GPU dưới dạng thống kê**: `gpu_readback` đọc lại buffer hoặc texture và trả về `min`, `max`, `mean`, `zeroCount` cùng biểu đồ histogram. `render_capture_buffer` lưu depth, normals, motion hoặc opaque thành ảnh; với depth, công cụ còn trả về khoảng cách gần nhất và xa nhất.
- **Xem tác động của thay đổi dưới dạng chênh lệch**: `render_compare` báo cáo khác biệt giữa hai ảnh chụp bằng số điểm ảnh thay đổi, độ chênh trung bình / lớn nhất, hình chữ nhật bao và lưới. `render_capture_ab` chụp lại sau khi ẩn đối tượng và báo cáo chênh lệch.
- **Đo chi phí**: `render_stats` trả về số draw call, SetPass call, tam giác, đỉnh, đối tượng đổ bóng và hiệu quả gộp batch; `render_profile_frame` cho biết thời gian khung hình và cấp phát bộ nhớ được phân bổ vào đâu. `shader_batching_check` chỉ ra điều gì đang ngăn SRP Batcher.

Tham số và lưu ý của từng công cụ nằm ở mục [Rendering and shaders](docs/en/tools.md#rendering-and-shaders) trong tài liệu công cụ (tiếng Anh).

## Công cụ

[Tài liệu công cụ (tiếng Anh)](docs/en/tools.md) liệt kê 111 công cụ. Con số này bao gồm các công cụ có điều kiện, chỉ xuất hiện khi có gói Timeline, Recorder hoặc Test Framework.

Các công cụ hỗ trợ chẩn đoán (Console, `Editor.log`, trạng thái biên dịch, kiểm thử, cấu trúc phân cấp scene, đọc asset); tạo và chỉnh sửa GameObject, component, asset, scene, prefab và Animator Controller; kết xuất; Timeline và Recorder; build; chạy đoạn mã C#; và mô phỏng thao tác trong Editor. Mỗi lần gọi công cụ tạo hoặc chỉnh sửa được gộp thành một bước Undo.

Công cụ Timeline chỉ xuất hiện khi có `com.unity.timeline`; công cụ Recorder cần cả `com.unity.recorder` và `com.unity.timeline`; `test_run` và `test_results` cần `com.unity.test-framework`.

Danh sách đầy đủ cùng các lưu ý trước khi chỉnh sửa nằm trong [tài liệu công cụ (tiếng Anh)](docs/en/tools.md). Thêm `?group=diagnostics,authoring` vào URL MCP để `tools/list` chỉ trả về các nhóm đó. Ứng dụng khách nhận mô tả của mọi công cụ trong mỗi yêu cầu; dung lượng đó được ghi ở phần [Số liệu đo thực tế](#số-liệu-đo-thực-tế) bên dưới ([Kết nối ứng dụng khách MCP (tiếng Anh)](docs/en/mcp-clients.md)).

## Số liệu đo thực tế

Tất cả các số liệu dưới đây được đo vào ngày 2026-12-18, trên cùng một máy và trong cùng một ngày. Ở môi trường khác, số liệu sẽ khác.

| Hạng mục | Giá trị | Ghi chú |
|---|---|---|
| Khởi động CLI (`isuzu-unity-cli --version`) | p50 14,8 ms | Không kết nối tới Editor |
| `tools/list` của MCP (giữ kết nối) | p50 0,51 ms | Đo với Editor theo điều kiện bên dưới |
| Định nghĩa của toàn bộ công cụ (112 công cụ) | 31.994 token (khoảng 32.000) | Không lọc bằng `?group=` |
| Danh sách chỉ có tên công cụ (`isuzu-unity-cli tools` không có đối số) | 357 token | |

Điều kiện đo:

- Windows 11 Pro / Core i9-14900KF
- isuzu-unity-cli 4.4.2; máy chủ MCP (gói nhúng trong Editor) 4.4.1
- Khi đo `tools/list`, Unity Editor 6000.7.1f1 đã được khởi động sẵn, mở một dự án thực tế với 3.468 đối tượng trong scene. Đồng thời còn một Editor khác cũng đang chạy. Việc khởi động CLI không cần Editor, nhưng được đo cùng ngày trên cùng máy.
- Thời gian là giá trị p50 (trung vị) của 30 lần đo sau 3 lần khởi động làm nóng.
- Số token là JSON theo định dạng API, được đếm bằng `o200k_base` của tiktoken. Dùng tokenizer khác sẽ cho số khác.
- Con số 112 là số công cụ mà `tools/list` trả về trong môi trường này. Nó thay đổi tùy theo các gói đã cài đặt và các yếu tố tương tự.

Định nghĩa của toàn bộ công cụ cộng lại khoảng 32.000 token, không hề nhẹ, và ứng dụng khách nhận nó trong mỗi yêu cầu. Bạn có thể giảm lượng thực tế phải trả bằng cách thêm `?group=` vào URL MCP để chỉ giữ các nhóm cần thiết, hoặc tìm công cụ cần dùng trong danh sách chỉ có tên (357 token) rồi chỉ xem định nghĩa của công cụ đó bằng `isuzu-unity-cli tools <tên>`.

## Thêm công cụ

Viết một phương thức trong Editor.

```csharp
using System.Linq;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Core.Attributes;

internal static class MyTools
{
    [McpTool(
        "asset_find_by_type",
        "Find project assets of a given type. Prefer a narrow type and a small limit.",
        Idempotency = McpIdempotency.Safe)]
    public static string[] FindByType(
        [McpArg("type", "Unity type name, e.g. Material.")] string type,
        [McpArg("limit", "Maximum paths to return.")] int limit = 50)
    {
        return UnityEditor.AssetDatabase.FindAssets($"t:{type}")
            .Take(limit)
            .Select(UnityEditor.AssetDatabase.GUIDToAssetPath)
            .ToArray();
    }
}
```

Như vậy, công cụ đã có thể được gọi từ cả ứng dụng khách MCP lẫn CLI. JSON Schema được tạo từ chữ ký phương thức. Các thuộc tính mà `[McpTool]` chấp nhận được liệt kê trong [Kiến trúc (tiếng Anh)](docs/en/architecture.md).

Bạn cũng có thể thêm công cụ bằng tệp JSON mà không viết C#. Xem [Công cụ định nghĩa bằng JSON (tiếng Anh)](docs/en/defined-tools.md).

## Tài liệu

Các tài liệu kỹ thuật dưới đây hiện dùng tiếng Anh; CHANGELOG dùng tiếng Nhật.

- [Danh sách công cụ](docs/en/tools.md): toàn bộ công cụ và các lưu ý trước khi chỉnh sửa
- [Kết nối ứng dụng khách MCP](docs/en/mcp-clients.md): cấu hình từng ứng dụng khách, cầu nối Claude Desktop, thông tin giao thức
- [Tài liệu CLI](docs/en/cli.md): toàn bộ lệnh, chọn dự án, mã thoát, những tệp được lưu trên máy
- [Công cụ định nghĩa bằng JSON](docs/en/defined-tools.md): công cụ `probe`, `script` và `sequence` từ tệp JSON
- [Mô phỏng, ghi và phát lại thao tác trong Editor](docs/en/input-tools.md): `input_pointer`, `input_key`, `input_record`, `input_replay`
- [Kiến trúc](docs/en/architecture.md): sơ đồ, các lớp phía Editor, cài đặt, kiểm thử
- [Khắc phục sự cố](docs/en/troubleshooting.md)
- [Bảo mật](docs/en/security.md)
- [Chính sách ký mã (Code signing policy, tiếng Anh)](docs/en/code-signing-policy.md)
- [Cập nhật](docs/en/updating.md): cần chạy gì tùy theo phiên bản đang dùng
- [Chuyển từ v3](docs/en/migration-v3.md)
- [CHANGELOG](jp.shiranui-isuzu.unity-mcp/CHANGELOG.md)

## Bảo mật

Máy chủ chỉ lắng nghe trên `127.0.0.1`, và mọi yêu cầu trừ `OPTIONS` đều cần token Bearer. Hãy bảo vệ tệp mô tả kết nối và tệp token như thông tin xác thực: bất kỳ ai hoặc chương trình nào đọc được chúng đều có thể chạy mã trong Editor. Không có mã của gói trong bản build ứng dụng, kể cả Development Build. Chi tiết nằm trong [Bảo mật (tiếng Anh)](docs/en/security.md).

## Giấy phép

MIT
