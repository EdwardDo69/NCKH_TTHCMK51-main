# Trợ lý Chính luận

Hỏi đáp về Đảng, tra cứu văn kiện và hỗ trợ thẩm định bài viết chính luận.

## Chạy dự án

Trợ lý Chính luận dùng **Gemma 4 26B A4B** trên Ollama cục bộ. Cần cài Ollama trên máy Linux, có NVIDIA GPU 0 và môi trường Conda `nckh`. Có thể dùng bản Ollama cài sẵn hoặc đặt tệp thực thi tại `uploads/.ollama/runtime/bin/ollama`. Launcher dùng CUDA khi driver đủ mới. Với driver NVIDIA 470 trên máy dự án, launcher dùng Vulkan và cần `vulkaninfo` từ gói `vulkan-tools`. [Cài Ollama trên Linux](https://docs.ollama.com/linux)

Mở terminal chạy Ollama:

```bash
conda activate nckh
./scripts/ollama-nckh.sh serve
```

Mở terminal khác để tải model và cập nhật ứng dụng:

```bash
conda activate nckh
./scripts/ollama-nckh.sh pull gemma4:26b-a4b-it-q4_K_M
docker compose up -d --build
```

Compose trỏ đến `http://host.docker.internal:11434`. Trên Linux launcher mặc định lắng nghe ở địa chỉ của bridge `docker0`. Dùng `OLLAMA_HOST` và `OLLAMA_BASE_URL` nếu cần địa chỉ khác. Ngữ cảnh mặc định là 65.536 token và một lượt xử lý song song. Có thể kiểm tra model sau khi gửi một câu hỏi bằng `./scripts/ollama-nckh.sh ps`.

Mở [Trợ lý Chính luận](http://localhost:8080). Nếu phục vụ riêng thư mục `FrontEnd`, cấu hình `window.TTHCM_API_BASE` trước khi tải `api-client.js` và đặt `FRONTEND_ORIGIN` tương ứng.

- **Học sinh** có thể tự đăng ký, hỏi đáp, tra cứu và thẩm định tệp hoặc văn bản dán vào chatbot.
- **Giáo viên** có các chức năng trên, cùng kho nguồn và phần cấu hình ngưỡng. Tài khoản giáo viên được cấp quyền từ trang Quản trị hệ thống. Tài khoản vừa được đổi vai trò cần đăng nhập lại.
- Khi `SEED_DEMO_ACCOUNTS=true` và cơ sở dữ liệu chưa có tài khoản, dùng `student@demo.tthcm`, `teacher@demo.tthcm` hoặc `admin@demo.tthcm` với mật khẩu `Demo123!` để thử trên máy phát triển. Tắt tùy chọn này trong môi trường dùng thật.

## Thẩm định và cập nhật nguồn

Chọn **Thẩm định**, sau đó dán văn bản hoặc đính kèm tệp DOC, DOCX hoặc PDF. Báo cáo hiển thị từng bài nhận diện được, theo sáu tiêu chí. Một lượt nhận tối đa 10 MB và 60.000 ký tự sau khi đọc tệp. Đoạn dưới 30 từ được báo chưa đủ dữ kiện nhận diện. Với PDF, trình đọc xử lý tối đa 250 trang và dùng OCR tiếng Việt, tiếng Anh cho tối đa 20 trang không có chữ trong lớp văn bản.

Trong **Hỏi đáp**, chọn **Đính kèm tệp** rồi nhập câu hỏi về bài viết. Bạn cũng có thể chọn **Hỏi về bài này** dưới báo cáo thẩm định để hỏi tiếp về cùng nội dung. Chatbot hiển thị riêng đoạn trích đã kiểm chứng trong bài và nguồn tham khảo từ kho. Mỗi cuộc trò chuyện dùng một bài viết đang chọn. Với cuộc trò chuyện đã lưu, chủ tài khoản có thể mở **Đọc tài liệu** hoặc **Tải tệp gốc** ngay dưới tin nhắn. Nếu báo cáo cũ chỉ còn nội dung đã trích xuất, dùng **Gắn lại tệp gốc** để bổ sung bản gốc vào báo cáo. Tài liệu chưa gắn với cuộc trò chuyện được lưu tạm trong một giờ.

Giáo viên chọn **Kho tài liệu nguồn** để thêm tệp. Chọn loại **Văn kiện dùng để đối chiếu tính đảng** nếu tệp là căn cứ chính thức. Hệ thống đặt tên hiển thị dựa trên nội dung tệp. Giáo viên có thể sửa tên ở mục **Đọc tài liệu** và thêm đường dẫn gốc khi tải lên. Tệp gốc, văn bản đã đọc và thông tin nguồn được lưu trong `uploads/materials/.editorial/<mã tài liệu>/`. Kho lưu tối đa 100 tệp. DOC và DOCX tải lên kho đọc được tối đa 300.000 ký tự. PDF tải qua giao diện kho được xử lý trong nền với giới hạn 10 MB, 1.000 trang và 2.000.000 ký tự. Các trang dạng ảnh được OCR bằng tiếng Việt và tiếng Anh. Giao diện hiển thị tiến độ trong khi đọc.

Khi chạy bằng Docker Compose, dịch vụ nhập các tệp DOC, DOCX và PDF có sẵn trong `uploads/materials/DU LIEU`, kể cả thư mục con. Các văn kiện dùng để đối chiếu được khai báo bằng `Editorial__OfficialFiles` trong Compose. Bản ZIP được giữ nguyên. Trường hợp đã từng dùng volume `editorial-data`, có thể sao chép nội dung volume đó vào `uploads/materials/.editorial` trước khi khởi động để giữ nguồn và ngưỡng cũ.

Khi giáo viên xoá tài liệu nguồn, hệ thống chuyển tệp gốc, văn bản trích xuất và thông tin nguồn vào `uploads/materials/Thùng rác/<mã tài liệu>/` và gỡ tài liệu khỏi kho đang tra cứu.

Nguồn mới được lập chỉ mục ngay khi lưu thành công. Chatbot truy xuất các đoạn liên quan từ kho và đưa vào ngữ cảnh của Gemma 4 mỗi lượt. Quy trình này cập nhật kiến thức truy xuất (RAG), không fine-tune trọng số của model. Các cảnh báo đối chiếu hiển thị câu gốc, ngữ cảnh và đoạn văn kiện làm căn cứ để người duyệt đọc lại.

Kiểm tra trùng lặp tìm các chuỗi tối thiểu 8 từ liên tiếp trong toàn bộ kho, bỏ qua khác biệt chữ hoa, khoảng trắng và dấu câu. Hai tỷ lệ tính trên số từ của từng bài. Mỗi từ chỉ được tính một lần, ưu tiên phần đã nhận diện có ghi nguồn. Tỷ lệ trích dẫn có thể gồm nguồn được ghi rõ trong bài nhưng nằm ngoài kho. Mặc định cảnh báo khi vượt 30% trích dẫn có nguồn hoặc 20% trùng lặp chưa thấy ghi nguồn. Giáo viên điều chỉnh hai ngưỡng riêng. Phạm vi trùng lặp giới hạn ở tài liệu đã lập chỉ mục và khả năng nhận diện chuỗi từ tương ứng.

Ảnh Đảng kỳ của Eureka287 và Lasse Havelund được dùng dưới dạng PNG từ Wikimedia Commons theo giấy phép CC BY-SA 3.0. [Nguồn ảnh](https://commons.wikimedia.org/wiki/File:Flag_of_the_Communist_Party_of_Vietnam.svg) · [Giấy phép](https://creativecommons.org/licenses/by-sa/3.0/)
