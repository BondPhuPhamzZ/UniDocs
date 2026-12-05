# 📚 UniDocs - AI-Powered Document Management Platform

UniDocs is a modern, scalable web platform designed to streamline the sharing and management of study materials for university students. By integrating AI capabilities and a tiered subscription model, UniDocs provides an enhanced and highly efficient learning experience.

<img width="536" height="635" alt="Final" src="https://github.com/user-attachments/assets/023fceed-2e1e-4e6e-92f1-f086167786a7" />


## ✨ Key Features
- **AI-Assisted Summarization:** Summarizes selected file excerpts and answers questions with source passages on demand.
- **VIP Subscription Model:** A multi-tier account system with automated payment processing. VIP users enjoy dynamic download limits and exclusive premium features.
- **Secure Authentication:** Robust user authentication and authorization using Cookie Authentication and BCrypt password hashing.
- **Document Management:** Easy-to-use interface for uploading, categorizing, searching, and sharing digital resources.

## 📸 Core Features
1. AI Summarization
<img width="599" height="631" alt="Final" src="https://github.com/user-attachments/assets/6e9f7da5-0b1f-42d8-b916-d29c132aa6ad" />

2. Upgrade Plan
<img width="844" height="599" alt="Final" src="https://github.com/user-attachments/assets/86054332-c4bd-41dc-87de-81be5da446a8" />





## 🛠️ Tech Stack
- **Framework:** ASP.NET Core 8.0 MVC
- **Database ORM:** Entity Framework Core (Code-First Approach)
- **Database Engine:** Microsoft SQL Server
- **Security:** BCrypt.Net-Next
- **Containerization:** Docker

## Chạy UniDocs trên máy phát triển

Cài .NET 8 SDK và SQL Server. Chạy các lệnh sau từ thư mục chứa `UniDocs.sln`.

```powershell
git config --local core.hooksPath UniDocs/.githooks
dotnet restore UniDocs/UniDocs.csproj
```

Cấu hình mặc định dùng LocalDB. Nếu máy dùng SQL Server khác, đặt `ConnectionStrings:DefaultConnection` trong **Manage User Secrets** của project UniDocs. Khi khởi động, ứng dụng tự tạo hoặc nâng cấp database bằng EF Core migrations, kể cả database do bản cũ tạo. Hãy sao lưu trước khi nâng cấp dữ liệu cần giữ. Môn học mẫu chỉ được thêm khi database còn trống.

**Cấu hình Gemini.** Trong Visual Studio, bấm phải project UniDocs → **Manage User Secrets**, thêm trường chuỗi `GeminiApiKey` và lưu giá trị trên máy phát triển. Nếu dùng PowerShell, đoạn sau nhận khóa qua ô nhập ẩn, tránh đưa giá trị vào lịch sử lệnh.

```powershell
$geminiInput = Read-Host "Gemini API key" -AsSecureString
@{ GeminiApiKey = [Net.NetworkCredential]::new('', $geminiInput).Password } |
    ConvertTo-Json -Compress |
    dotnet user-secrets set --project UniDocs/UniDocs.csproj
Remove-Variable geminiInput

dotnet run --project UniDocs/UniDocs.csproj --launch-profile UniDocs
```

Máy chủ triển khai đọc các giá trị từ kho secret của môi trường chạy. Dùng tên `GeminiApiKey`, `ConnectionStrings__DefaultConnection`, `VnPay__TmnCode` và `VnPay__HashSecret`. Có thể chọn model bằng `Gemini__Model`. Model mặc định là `gemini-3.5-flash-lite`. Với database mới cần tài khoản quản trị ban đầu, cung cấp `BootstrapAdmin__Email` và `BootstrapAdmin__Password` cho lần khởi động đầu tiên rồi gỡ khỏi cấu hình. Với tài khoản đã tồn tại, đổi mật khẩu ngay trong hệ thống. User Secrets dành cho máy phát triển. [Microsoft Learn](https://learn.microsoft.com/en-us/aspnet/core/security/app-secrets?view=aspnetcore-8.0)

## AI đọc tài liệu như thế nào?

1. Mở một tài liệu và chọn **Read with AI**. Để trống câu hỏi để tóm tắt, hoặc nhập một câu có thuật ngữ trong bài. Ví dụ, với đề cương có mục “chuẩn hóa dữ liệu”, hãy thử hỏi “Chuẩn hóa dữ liệu gồm những bước nào?”.
2. UniDocs kiểm tra quyền xem rồi đọc phần chữ trong PDF, nội dung chính của DOCX hoặc chữ trên slide PPTX. Mỗi đoạn dài tối đa 1.100 ký tự và chồng 120 ký tự với đoạn kế tiếp trong cùng phần. PDF giữ số trang. DOCX giữ số đoạn. PPTX hiển thị mã phần slide trong tệp.
3. Với câu hỏi, bộ truy xuất xếp hạng đoạn có từ trùng với câu hỏi, ưu tiên từ xuất hiện ở ít đoạn. Với tóm tắt, nó lấy tối đa tám đoạn trải từ đầu đến cuối. Máy chủ gửi câu hỏi và các đoạn đã chọn cho Gemini. Mở **Source passages** để xem đoạn gốc và vị trí trong tài liệu. Danh sách mặc định thu gọn và vẫn mở được khi Gemini gặp lỗi sau khi UniDocs tìm thấy đoạn phù hợp. Đây là RAG dùng từ khóa. [RAG trong .NET](https://learn.microsoft.com/en-us/dotnet/ai/conceptual/rag)
4. Tệp đã tải lên trước đây dùng được nếu bản gốc còn trong thư mục uploads. Phần trích và bản tóm tắt có cache tối đa 30 phút trên từng tiến trình. Tên, kích thước hoặc thời điểm sửa tệp thay đổi sẽ tạo khóa cache mới. Chỉ bản tóm tắt được lưu lại để dùng chung.

**Giới hạn.** Phần đọc AI nhận tệp tới 12 MiB, tối đa 300 trang PDF hoặc phần slide, 600 đoạn và giới hạn XML. PDF scan có thể chạy OCR nếu máy chủ đã cài công cụ nhận dạng. Tóm tắt dài chỉ dựa trên các đoạn được chọn. Biểu đồ, hình ảnh, công thức dạng hình, bảng tính và định dạng Office cũ cần một luồng xử lý khác. Với câu hỏi dùng từ đồng nghĩa, đối chiếu trích đoạn trước khi dùng kết quả học tập.

## Form và kiểm thử

Trang chi tiết tải PDF khi người đọc chọn **Open PDF preview**. Nút yêu thích gửi trạng thái mong muốn và cập nhật ngay tại chỗ. Form thường vẫn có thể gửi theo luồng MVC. Thanh lọc môn học đếm tài liệu đã duyệt ngay trong SQL. AI giới hạn ba tác vụ đọc đồng thời, 15 yêu cầu/phút cho mỗi người dùng và 60 yêu cầu/phút cho mỗi tiến trình.

Tệp tải lên được kiểm tra theo nội dung thật, không chỉ theo phần mở rộng. UniDocs từ chối tệp hỏng, tệp đặt mật khẩu, tệp có macro và tệp đã có trong thư viện. Mỗi tài khoản đăng tối đa 20 tài liệu/ngày và được cộng 2 credit cho mỗi tệp mới trong 5 tệp đầu ngày. Ngày tính theo giờ Việt Nam.

```powershell
dotnet test UniDocs/Tests/UniDocs.Tests.csproj
```

Bộ test chạy cả ứng dụng thật trên một database tạm rồi xoá database đó. Trên Windows, nó dùng LocalDB. Trên hệ điều hành khác, đặt `UNIDOCS_TEST_SQL` thành chuỗi kết nối SQL Server có quyền tạo database, nếu không các test này được bỏ qua. Các test dùng tài liệu tổng hợp và mô phỏng phản hồi Gemini, VNPay. Để kiểm tra kết nối thật sau khi cấu hình khóa, hãy tải lên PDF hai trang với một thông tin đặc trưng ở trang hai, hỏi về thông tin đó rồi đối chiếu câu trả lời và **Page 2** trong phần trích dẫn.

## Bật OCR và ảnh xem trước PDF

UniDocs đọc lớp chữ gốc trước. Với trang PDF chứa ảnh và thiếu chữ, Poppler dựng ảnh trang, rồi Tesseract nhận dạng chữ tiếng Việt và tiếng Anh trên máy chủ. UniDocs dùng số trang gốc trong kết quả tìm kiếm. Gemini nhận câu hỏi và đoạn chữ được chọn. Ảnh scan gốc được xử lý tại máy chủ UniDocs.

- Windows. Cài [Poppler](https://github.com/oschwartz10612/poppler-windows/releases) và [Tesseract](https://github.com/tesseract-ocr/tesseract/releases). Kiểm tra `tesseract --list-langs` có `eng` và `vie`. Nếu thiếu tiếng Việt, đặt `vie.traineddata` từ [tessdata_fast](https://github.com/tesseract-ocr/tessdata_fast) vào thư mục `tessdata`.
- Ubuntu hoặc Debian. Cài `poppler-utils`, `tesseract-ocr`, `tesseract-ocr-eng` và `tesseract-ocr-vie`. UniDocs mặc định tìm `pdftoppm` và `tesseract` trên `PATH`.
- Trong môi trường Development, nếu công cụ nằm ngoài `PATH`, tạo `UniDocs/appsettings.Local.json` ở cạnh project và dùng cấu hình ví dụ bên dưới. Git bỏ qua tệp này và bản publish không đóng gói nó. Khi chạy server hoặc container, cài công cụ trong môi trường chạy và dùng `PdfTools__PopplerPath`, `PdfTools__TesseractPath`, `PdfTools__TessdataPath` nếu cần. Dockerfile Linux đã có sẵn Poppler, Tesseract và dữ liệu `vie`, `eng`.

```json
{
  "PdfTools": {
    "PopplerPath": "D:/tools/poppler/Library/bin/pdftoppm.exe",
    "TesseractPath": "D:/tools/tesseract/tesseract.exe",
    "TessdataPath": "D:/tools/tesseract/tessdata",
    "OcrLanguages": "vie+eng"
  }
}
```

Khởi động lại ứng dụng để đọc cấu hình. Mở PDF scan có một đoạn chữ dễ đọc và kiểm tra cả câu trả lời lẫn số trang dưới **Source passages**. OCR giới hạn 24 trang ảnh trong tệp PDF tối đa 12 MiB. Với tài liệu dài, hãy tải lên phần cần hỏi. Với DOCX/PPTX chỉ chứa ảnh, xuất sang PDF để chạy OCR.

Trang chủ và danh sách tài liệu dùng ảnh JPEG trang đầu của PDF đã duyệt. Trình duyệt tải ảnh gần vùng đang xem. UniDocs giữ ảnh trong cache giới hạn dung lượng của tiến trình. Card vẫn hiện biểu tượng định dạng khi file không có ảnh xem trước.

## Đăng ký và kiểm thử VNPay Sandbox

1. Chạy profile **UniDocs** với database thử và một Dev Tunnel HTTPS công khai. Giữ ứng dụng chạy trong lúc kiểm thử.
2. Gọi `GET /Payment/Ipn` qua địa chỉ HTTPS của tunnel. Yêu cầu không có chữ ký dự kiến trả `{"RspCode":"97","Message":"Missing signature"}`. Phản hồi này xác nhận endpoint có thể nhận yêu cầu từ bên ngoài.
3. Mở [form đăng ký merchant Sandbox](https://sandbox.vnpayment.vn/devreg/). Dùng địa chỉ HTTPS của UniDocs cho ô Website và địa chỉ đó nối với `/Payment/Ipn` cho ô IPN URL.
4. Sau khi nhận email, lưu `VnPay:TmnCode` và `VnPay:HashSecret` trong **Manage User Secrets**. Project dùng `VS_TUNNEL_URL` do Visual Studio cung cấp để tạo địa chỉ quay lại. Có thể đặt `VnPay:PublicBaseUrl` thành URL HTTPS gốc khi muốn chỉ định địa chỉ. Trên máy chủ, tên cấu hình tương ứng là `VnPay__PublicBaseUrl`.
5. Chạy lại app, đăng nhập tài khoản thử và chọn gói ở `/Payment/Pricing`. Dùng thẻ thử trong tài liệu VNPay. Sau khi có IPN hợp lệ, kiểm tra ngày hết hạn VIP trong hồ sơ. Trình duyệt có thể quay lại trước IPN và thấy thông báo chờ xác nhận. [Đặc tả PAY](https://sandbox.vnpayment.vn/apis/docs/thanh-toan-pay/pay.html) · [Thông tin thẻ test](https://sandbox.vnpayment.vn/apis/docs/gioi-thieu/)

Migrations tạo bảng đơn VNPay, vì vậy tài khoản SQL của ứng dụng cần quyền thay đổi schema. Nếu IPN không đến, quản trị viên mở **Admin → VIP Payments** để hỏi lại VNPay sau khi hết 15 phút thanh toán. Endpoint IPN lưu kết quả và cập nhật VIP trong cùng giao dịch SQL. Return URL hiển thị trạng thái từ database.

Các bước đưa lên máy chủ nằm trong [DEPLOYMENT.md](UniDocs/DEPLOYMENT.md).
