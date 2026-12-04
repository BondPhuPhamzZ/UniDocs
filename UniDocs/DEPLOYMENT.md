# Triển khai UniDocs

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

Khi chạy ứng dụng, gắn ổ đĩa vào `/var/lib/unidocs/documents` và cấp quyền
ghi cho người dùng của container. Cấp cấu hình SQL Server, Gemini và VNPay
qua kho bí mật hoặc biến môi trường do máy chủ quản lý. Ứng dụng lắng nghe
trên cổng 8080. Môi trường chạy ngoài container cần cài `pdftoppm` và
`tesseract` với dữ liệu `eng`, `vie` hoặc cấu hình đường dẫn bằng nhóm `PdfTools`.
OCR mặc định ưu tiên tiếng Việt với `vie+eng`. Dùng `PdfTools__OcrLanguages`
để đặt thứ tự khác nếu bộ tài liệu triển khai chủ yếu dùng ngôn ngữ khác.
Sau khi triển khai, thử ảnh bìa từ PDF có chữ và Read with AI từ PDF scan tiếng Việt.

## VNPay trên staging

Xác nhận website của merchant Sandbox đã được VNPay phê duyệt và
`VnPay__TmnCode`, `VnPay__HashSecret` thuộc cùng merchant. Đăng ký IPN
`https://<staging-host>/Payment/Ipn` và đặt `VnPay__PublicBaseUrl`
thành HTTPS công khai của staging. Với một giao dịch test, xác minh
đơn được thanh toán qua IPN, VIP chỉ được cộng một lần khi IPN được gửi lại,
và trang trả về hiển thị đúng trạng thái. Giữ giá trị khóa trong cấu hình máy chủ.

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
