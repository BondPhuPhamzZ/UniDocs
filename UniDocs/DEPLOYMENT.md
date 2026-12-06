# Triển khai UniDocs

## Cấu hình bắt buộc

| Tên | Giá trị |
| --- | --- |
| `ConnectionStrings__DefaultConnection` | Chuỗi kết nối SQL Server có `MultipleActiveResultSets=true` |
| `DocumentStorage__Root` | Thư mục bền vững cho tệp tài liệu |
| `DataProtection__KeysPath` | Thư mục bền vững cho khóa ký cookie và liên kết ảnh |
| `AllowedHosts` | Tên miền công khai, ví dụ `unidocs.example` |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` khi có reverse proxy đứng trước |
| `GeminiApiKey` | Khóa Gemini. Nếu thiếu, Read with AI chỉ trả về đoạn nguồn |
| `VnPay__TmnCode`, `VnPay__HashSecret`, `VnPay__PublicBaseUrl` | Merchant và địa chỉ HTTPS công khai. Nếu thiếu, không thể mua VIP |
| `BootstrapAdmin__Email`, `BootstrapAdmin__Password` | Chỉ cho lần khởi động đầu tiên, sau đó gỡ bỏ |

Ngoài môi trường Development, cookie đăng nhập chỉ được gửi qua HTTPS. Đặt UniDocs
sau một proxy có chứng chỉ TLS và không mở cổng 8080 ra Internet. Ứng dụng tin header
`X-Forwarded-For` khi bật `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, nên proxy phải
ghi đúng địa chỉ người dùng. Giới hạn đăng nhập dựa vào địa chỉ này.
Proxy cần cho phép nội dung yêu cầu tối thiểu 51 MiB để nhận tệp 50 MiB.

`/health/live` cho biết tiến trình đang chạy. `/health/ready` kiểm tra thêm
database và quyền ghi vào thư mục tài liệu. Dùng `/health/ready` để quyết định
có đưa lưu lượng vào máy chủ hay không.

## Nâng cấp database

1. Dừng bản cũ, sao lưu database và thư mục tài liệu. Thử khôi phục bản sao lưu ở nơi khác.
2. Khởi động bản mới. Ứng dụng tự chạy migrations trước khi nhận yêu cầu. Nhiều phiên bản
   khởi động cùng lúc sẽ chờ nhau. Tài khoản SQL cần quyền thay đổi schema.
3. Nếu có tài khoản trùng email, email dài hơn 256 ký tự hoặc môn học trùng mã, ứng dụng dừng và ghi rõ
   lý do vào log (`Upgrade stopped: ...`). Sửa dữ liệu theo thông báo rồi khởi động lại.
4. Mở `/health/ready`, đăng nhập, tìm kiếm, tải xuống một tệp cũ.

Sau lần nâng cấp này mọi người cần đăng nhập lại. Mật khẩu cũ vẫn dùng được,
mật khẩu mới cần từ 8 đến 72 ký tự. Tệp đăng trước bản này chưa có mã băm nên
không được dùng để phát hiện tệp trùng. Để quay lại bản cũ, khôi phục cả database
và thư mục tài liệu từ cùng một bản sao lưu.

## Tệp tài liệu

UniDocs mặc định lưu tệp vào `App_Data/documents`. Trên máy chủ, đặt
`DocumentStorage__Root` thành đường dẫn tuyệt đối tới ổ đĩa bền vững bên ngoài web root.
Sao lưu thư mục tệp cùng cơ sở dữ liệu. Giữ các bản sao riêng tư đủ lâu để có thể khôi phục.

Khi chuyển bản cũ, sao chép nội dung từ `wwwroot/uploads` vào thư mục mới
với nguyên tên tệp. Dừng ghi trên bản cũ hoặc đồng bộ chênh lệch trước khi đổi
lưu lượng. Xác minh cả PDF lẫn Office qua trang chi tiết và nút tải xuống.
Cột `FilePath` giữ khóa lưu trữ hiện có nên không cần sửa dữ liệu SQL.
Trong quá trình chuyển, ứng dụng có thể đọc tệp cũ trên máy chủ qua các
điểm vào có kiểm tra quyền. Cấu hình proxy và CDN phải chuyển yêu cầu qua
UniDocs và vô hiệu hoá hoặc xoá khỏi bộ nhớ đệm các URL công khai `/uploads` cũ.

## Container Linux

Chạy từ thư mục chứa `UniDocs.sln`.

```powershell
docker build -f UniDocs/Dockerfile -t unidocs:staging .
docker run --rm --entrypoint tesseract unidocs:staging --list-langs
docker run --rm --entrypoint pdftoppm unidocs:staging -v
```

Khi chạy ứng dụng, gắn ổ đĩa bền vững vào `/var/lib/unidocs/documents` và
`/var/lib/unidocs/keys`, rồi cấp quyền ghi cho người dùng của container.
Nếu mất thư mục `keys`, mọi người phải đăng nhập lại. Không công khai thư mục này. Cấp cấu hình SQL Server, Gemini và VNPay
qua kho bí mật hoặc biến môi trường do máy chủ quản lý. Ứng dụng lắng nghe
trên cổng 8080. Môi trường chạy ngoài container cần cài `pdftoppm` và
`tesseract` với dữ liệu `eng`, `vie` hoặc cấu hình đường dẫn bằng nhóm `PdfTools`.
OCR mặc định ưu tiên tiếng Việt với `vie+eng`. Dùng `PdfTools__OcrLanguages`
để đặt thứ tự khác nếu bộ tài liệu triển khai chủ yếu dùng ngôn ngữ khác.
Sau khi triển khai, thử ảnh bìa từ PDF có chữ và Read with AI từ PDF scan tiếng Việt.

## Triển khai một máy chủ bằng Docker Compose

Các cấu hình nằm ở [deploy/](../deploy/). Tạo tệp môi trường từ mẫu
`unidocs.env.example` và lưu bên ngoài repository. Đặt `UNIDOCS_VERSION` theo
tag của image, `COMPOSE_FILE` trỏ tới cấu hình và `COMPOSE_ENV_FILES` trỏ tới
tệp môi trường. Giữ tệp môi trường cũ khi tái sử dụng volume SQL Server.

Từ thư mục giải pháp, chạy `docker compose config -q`, build image theo
Dockerfile ở trên với tag khớp `UNIDOCS_VERSION`, rồi khởi động theo thứ tự:

```powershell
docker compose up -d --wait db
docker compose exec -T db /opt/mssql-tools18/bin/sqlcmd -C -b -S localhost -U sa -i /unidocs/create-database.sql
docker compose up -d --wait
docker compose ps
```

Cấu hình gốc dùng Caddy cho HTTPS cục bộ. Khi chạy công khai trên máy Windows,
dùng project Compose và tệp môi trường riêng. Ghép cấu hình gốc với đúng một
trong hai tệp `compose.cloudflare.yml` hoặc `compose.ngrok.yml`. Kiểm tra lại
cú pháp, địa chỉ HTTPS công khai và `/health/ready` trước khi nhận lưu lượng.

Trước khi cập nhật, ghi lại phiên bản cũ, dừng proxy để ngừng nhận yêu cầu mới
và chạy `deploy/backup.sh` với thư mục sao lưu riêng. Trên Windows, chạy bằng
Git Bash với `MSYS_NO_PATHCONV=1`. Kiểm `SHA256SUMS` và định kỳ chạy
`deploy/sql/restore-test.sql` trong SQL Server để so sánh dữ liệu phục hồi.
Sau khi sao lưu, đặt phiên bản image mới, chạy `docker compose up -d --wait`
và kiểm tra readiness cùng một tài liệu đã có.

Để khôi phục, dừng proxy và ứng dụng. Kiểm mã băm, phục hồi database từ
`UniDocs.bak`, chạy lại `create-database.sql` để gắn quyền truy cập và phục
hồi cả tài liệu lẫn khóa Data Protection từ `files.tar` của cùng bản sao.
Khởi động đúng phiên bản tương thích và xác nhận có thể đăng nhập, xem tài
liệu. Việc phục hồi ghi đè cần được duyệt và phải có bản sao dữ liệu hiện tại.

## VNPay trên staging

Xác nhận website của merchant Sandbox đã được VNPay phê duyệt và
`VnPay__TmnCode`, `VnPay__HashSecret` thuộc cùng merchant. Đăng ký IPN
`https://<staging-host>/Payment/Ipn` và đặt `VnPay__PublicBaseUrl`
thành HTTPS công khai của staging. Với một giao dịch test, xác minh
đơn được thanh toán qua IPN, VIP chỉ được cộng một lần khi IPN được gửi lại,
và trang trả về hiển thị đúng trạng thái. Giữ giá trị khóa trong cấu hình máy chủ.

Nếu IPN bị mất, mở **Admin → VIP Payments** và chọn kiểm tra đơn sau khi hết 15 phút
thanh toán. UniDocs hỏi VNPay bằng lệnh `querydr`, xác minh chữ ký và chỉ cộng VIP một lần.
Hãy thử nút này với một giao dịch Sandbox thật trước khi mở bán. Khi chuyển sang môi trường
thật, đổi cả `VnPay__BaseUrl` và `VnPay__ApiUrl` sang địa chỉ VNPay cung cấp, vì giá trị
mặc định của cả hai là Sandbox.

## Đánh giá Read with AI

Luồng đọc trích văn bản và số trang từ PDF, chạy OCR cho trang scan và một số
trang có ảnh lớn kèm ít văn bản. Với tài liệu xuất bốn slide trên một trang
và có đủ dấu hiệu bố cục, UniDocs trích riêng từng ô. Scan một cột hoặc
bố cục chưa xác định được vẫn dùng nhận dạng khối trên toàn trang.
Ảnh chụp nền tối đủ lớn trong một ô có thể được tăng tương phản và đọc lại
riêng với một giới hạn thời gian ngắn.
Nguồn OCR có thể kèm ảnh vùng gốc và dấu hiệu cần đối chiếu. Liên kết ảnh
có hiệu lực 30 phút, gắn với bản tệp đã đọc và kiểm tra lại quyền xem khi mở.
Khi chạy nhiều phiên bản ứng dụng sau bộ cân bằng tải, dùng chung kho
khóa ASP.NET Core Data Protection để các phiên bản xác minh được liên kết.

Câu hỏi dùng BM25 trên các từ đã chuẩn hóa, ưu tiên cụm khớp nguyên văn và
đoạn OCR có chất lượng tốt hơn. Yêu cầu như `tóm tắt trang 8` chỉ đọc trang
PDF đã chỉ định nếu chưa có bản trích xuất lưu trong bộ nhớ.
Câu tiếng Việt thiếu kết quả đáng tin có thể được gửi tới Gemini để lấy
thêm từ khóa tiếng Anh, tối đa một yêu cầu bổ sung. Lượt dịch chỉ nhận câu
hỏi, còn nguồn trả lời vẫn lấy từ tài liệu và phạm vi trang đã chọn.
Mỗi câu hỏi gửi tối đa 5 đoạn với nhãn nguồn cho Gemini, còn tóm tắt dùng
tối đa 8 đoạn mẫu và báo khi chỉ dựa trên mẫu. DOCX và PPTX vẫn đọc phần chữ.

Với yêu cầu như `Tóm tắt trang 10 của tài liệu`, UniDocs lấy mẫu từ trang
đã chỉ định. Phần diễn giải dùng ngôn ngữ của câu hỏi, hoặc ngôn ngữ
chính của tài liệu khi ô câu hỏi trống. Tên riêng, mã và nhãn nguồn giữ nguyên.
Câu hỏi và trích đoạn được gửi dưới dạng dữ liệu tách khỏi chỉ dẫn hệ thống.
UniDocs loại các chỉ dẫn điều khiển rõ ràng và chỉ chấp nhận đầu ra văn bản.

Hỏi đáp và dịch từ khóa dùng chung circuit breaker trong tiến trình.
Nếu Gemini trả `429`, UniDocs chờ theo `Retry-After` hoặc 60 giây nếu
thiếu thời gian chờ hợp lệ. Sau ba lỗi tạm thời liên tiếp, thời gian
nghỉ mặc định là 30 giây. Hết thời gian này, chỉ một yêu cầu được thử
lại trước khi mở luồng bình thường. Bản tóm tắt đã lưu đệm tiếp tục
được phục vụ. Trên nhiều máy chủ, mỗi tiến trình có trạng thái riêng.

Trên staging, giữ một bộ 40–50 câu hỏi đã gắn trang hoặc đoạn bằng chứng.
Bao gồm PDF scan, trang trộn, truy vấn không dấu, tên hàm, câu hỏi chéo ngôn
ngữ và câu hỏi không có đáp án. Đo tỷ lệ tìm đúng nguồn trong 5 đoạn đầu,
độ chính xác của câu trả lời theo bằng chứng và độ trễ p95. Dùng cùng bộ câu
hỏi khi thử embeddings đa ngôn ngữ và hợp nhất kết quả từ khóa với kết quả
ngữ nghĩa. Chỉ bật luồng đó sau khi xác nhận được chất lượng, độ trễ và
cách xử lý dữ liệu tài liệu với nhà cung cấp hoặc mô hình cục bộ.
