# 🎱 Tài liệu Thiết kế & Kiến trúc Kỹ thuật: Game Bi-a 3D Thực Tế

> **Nền tảng mục tiêu:** Mobile (Android / iOS) — Ưu tiên nhẹ, mượt 60 FPS
>
> **Engine:** Godot 4.x (.NET / C#) — Renderer: **Mobile**
>
> **Trọng tâm:** Mô phỏng vật lý bi-a thực tế bằng Custom Physics Solver (không phụ thuộc Physics Engine mặc định).

## 1. Tổng quan Dự án & Tầm nhìn

### 1.1. Mục tiêu cốt lõi

Xây dựng một tựa game bi-a 3D trên thiết bị di động có **cảm giác đánh chân thực như ngoài đời**, trong đó người chơi có thể thực hiện đầy đủ các kỹ thuật nâng cao:

* **Đánh thường (Center Hit / Follow / Draw):** Điều khiển điểm chạm cơ (tip offset) để tạo xoáy tới (topspin), xoáy lùi (backspin).

* **A-băng (Bank Shot / Kick Shot):** Tính toán chính xác độ nảy của băng cao su kết hợp với **xoáy ngang (English / Sidespin)** và **hiệu ứng Throw (truyền xoáy khi va chạm)**.

* **Nhảy bi (Jump Shot):** Nâng góc cơ (elevation angle), lực phản hồi từ mặt đá đẩy bi cái bay lên theo trục thẳng đứng, vượt qua bi chắn.

* **Masse (Đánh xoáy cong đường bi):** Kết hợp góc nâng cơ cao + xoáy cực đại khiến lực ma sát trượt trên mặt nỉ bẻ cong quỹ đạo bi.

### 1.2. Tại sao chọn Godot 4 (.NET/C#) + Renderer Mobile?

* **Siêu nhẹ:** Dung lượng build APK/IPA nhỏ gọn, thời gian khởi động nhanh trên máy cấu hình trung bình/thấp.

* **Tách biệt hoàn toàn Vật lý & Đồ họa:** Phần lõi `PhysicsSolver` viết bằng C# thuần (dùng `struct`, không kế thừa `Node`), cho phép chạy vòng lặp **sub-stepping 1000Hz–2000Hz** mà không gây tụt FPS trên mobile.

* **Hỗ trợ Workflow AI/IDE tốt:** Dễ dàng chỉnh sửa code C# trong VS Code / Antigravity và viết Unit Test độc lập cho các bài toán va chạm.

## 2. Cơ chế Vật lý Bi-a Thực Tế (Core Physics Model)

> ⚠️ **Nguyên tắc vàng:** Không dùng `RigidBody3D` mặc định của Godot để tính lăn/va chạm bi vì sai số cao ở tốc độ lớn và không mô phỏng chính xác quá trình chuyển từ **trượt (sliding)** sang **lăn (rolling)** cũng như **masse**.

### 2.1. Trạng thái của một quả bi (`BallState`)

Mỗi quả bi $i$ tại thời điểm $t$ được biểu diễn bởi các đại lượng vật lý:

* Vị trí tâm bi: $\vec{p} = (x, y, z)$ *(Quy ước trục Y hướng lên trên trong Godot)*

* Vận tốc dài: $\vec{v} = (v_x, v_y, v_z)$

* Vận tốc góc (xoáy): $\vec{\omega} = (\omega_x, \omega_y, \omega_z)$

* Bán kính bi: $R \approx 0.028575\text{ m}$ (chuẩn 2.25 inch cho bi Pool)

* Khối lượng bi: $m \approx 0.17\text{ kg}$

* Mô-men quán tính hình cầu đặc: $I = \frac{2}{5} m R^2$

### 2.2. Các trạng thái chuyển động (Motion States)

Trong mỗi bước thời gian nhỏ $\Delta t$, bi sẽ ở một trong các trạng thái:

1. **Standing (Đứng yên):** $\vec{v} = 0$ và $\vec{\omega} = 0$.

2. **Spinning (Xoáy tại chỗ):** $\vec{v} = 0$, nhưng thành phần xoáy ngang $\omega_y \neq 0$ (giảm dần bởi ma sát xoáy $M_z$).

3. **Sliding (Trượt trên mặt nỉ):**
   Xảy ra khi vận tốc điểm tiếp xúc giữa đáy bi và mặt nỉ $\vec{u} \neq 0$:
   

   $$
   \vec{u} = \vec{v}_{xz} + \vec{\omega} \times (0, -R, 0)
   $$

   * **Lực ma sát trượt:** $\vec{F}_k = -\mu_k m g \frac{\vec{u}}{\vert{}\vec{u}\vert{}}$ (luôn ngược chiều trượt $\vec{u}$).

   * **Đây là lúc hiệu ứng Masse & Draw/Follow hoạt động:** $\vec{F}_k$ bẻ cong vector vận tốc $\vec{v}_{xz}$ đồng thời tạo mô-men xoắn $\vec{\tau} = (0, -R, 0) \times \vec{F}_k$ làm biến đổi $\vec{\omega}$ cho đến khi $\vec{u} \to 0$.

4. **Rolling (Lăn thuần túy):**
   Khi $\vert{}\vec{u}\vert{} \approx 0$, bi chuyển sang lăn đều, chịu **lực cản lăn** $\mu_r$ (nhỏ hơn nhiều so với ma sát trượt $\mu_k$):
   

   $$
   \vec{a}_{roll} = -\mu_r g \frac{\vec{v}_{xz}}{\vert{}\vec{v}_{xz}\vert{}}
   $$

5. **Airborne (Đang bay — Nhảy bi):**
   Khi $y > R$ hoặc $v_y > 0$:

   * Chịu gia tốc trọng trường $a_y = -g$ ($g \approx 9.81\text{ m/s}^2$).

   * Bỏ qua ma sát nỉ cho đến khi bi rơi chạm mặt bàn ($y \le R$), lúc này tính va chạm phản hồi mặt đá (hệ số đàn hồi $e_{table} \approx 0.5 - 0.6$).

### 2.3. Mô phỏng cú đánh từ Cơ (Cue Strike)

Người chơi điều khiển 4 thông số đầu vào:

* **Hướng ngắm (Yaw angle):** $\phi$

* **Góc nâng cơ (Elevation angle):** $\theta \in [0^\circ, 85^\circ]$ *(góc lớn dùng cho Jump Shot & Masse)*

* **Điểm chạm đầu cơ (Tip Offset):** $(a, b)$ với $a^2 + b^2 < R^2$

  * $a$: lệch trái/phải (tạo English).

  * $b$: lệch trên/dưới (tạo Follow/Draw).

* **Lực đánh (Stroke Power):** $F$ (hoặc vận tốc đầu cơ $v_{cue}$).

Khi cơ chạm bi cái, truyền xung lượng $J$:

* **Nhảy bi (Jump Shot):** Nếu $\theta$ đủ lớn ($> 25^\circ - 45^\circ$) và lực đánh hướng xuống mặt đá, thành phần vận tốc $v_y < 0$ đập vào mặt đá cứng tạo phản lực bật ngược lên ($v_y' = -e_{table} v_y$), đưa bi bay lên không trung.

* **Masse:** Nếu $\theta$ lớn ($> 45^\circ$) kết hợp độ lệch ngang $a$ lớn, bi nhận vận tốc ngang $\vec{v}_{xz}$ rất nhỏ nhưng xoáy $\vec{\omega}$ cực đại $\rightarrow$ lực ma sát trượt $\vec{F}_k$ kéo bi uốn cong gắt.

### 2.4. Va chạm Bi - Bi & Bi - Băng

* **Va chạm Bi - Bi:** Sử dụng mô hình xung lượng đàn hồi ($e_{ball} \approx 0.92 - 0.96$) kết hợp **ma sát tiếp xúc giữa 2 bi** ($\mu_{ball} \approx 0.05$) để tái tạo hiệu ứng **Throw (cắt bi bị lệch góc do ma sát & truyền xoáy)**.

* **Va chạm Bi - Băng (A-băng):** Sử dụng hệ số đàn hồi băng $e_{rail} \approx 0.72 - 0.80$ và tính lại vận tốc góc theo phương tiếp tuyến của thành băng để mô phỏng chính xác việc áp-phê (English) làm **mở góc** hoặc **khép góc** khi a-băng.

## 3. Kiến trúc Phần mềm & Cấu trúc Thư mục (Godot 4 .NET)

Áp dụng nguyên tắc **Tách biệt Logic (Pure C#) khỏi Presentation (Godot Nodes)**:

```
billiards/
├── project.godot
├── assets/
│   ├── models/              # File .glb/.gltf (bàn, băng, bi, cơ)
│   ├── textures/            # Texture nỉ, vân gỗ, số trên bi
│   ├── materials/           # StandardMaterial3D (tối ưu cho Mobile renderer)
│   └── audio/               # SFX chạm bi, chạm băng, chạm đầu cơ (nhiều mức pitch/volume)
├── scenes/
│   ├── Main.tscn            # Scene chính
│   ├── Table.tscn           # Bàn bi-a, thành băng, lỗ, ánh sáng
│   ├── Ball.tscn            # Prefab 1 quả bi (MeshInstance3D + shadow)
│   ├── Cue.tscn             # Gậy cơ 3D
│   └── HUD.tscn             # Giao diện lực đánh, chọn điểm chạm đầu cơ, nâng góc cơ
└── src/
    ├── Physics/             # [PURE C# - Không phụ thuộc Node của Godot]
    │   ├── BallState.cs     # Struct dữ liệu vật lý của bi
    │   ├── TableSpec.cs     # Kích thước bàn chuẩn, tọa độ băng & lỗ
    │   ├── PhysicsSolver.cs # Vòng lặp sub-stepping, masse, jump, collision
    │   └── ShotPredictor.cs # Giả lập nhanh quỹ đạo tương lai (vẽ đường ngắm)
    ├── Game/                # [Godot Nodes - Đồng bộ hiển thị & luật chơi]
    │   ├── TableManager.cs  # Khởi tạo bi, gọi PhysicsSolver mỗi frame, cập nhật vị trí/quaternion
    │   ├── CueController.cs # Nhận input cảm ứng: xoay góc, nâng cơ, kéo lực
    │   ├── CameraRig.cs     # Camera xoay quanh bàn, zoom gần bi cái, góc nhìn top-down
    │   └── RuleEngine.cs    # Luật 8-ball / 9-ball (tính lỗi, lượt đánh, bi vào lỗ)
    └── UI/
        ├── SpinPad.cs       # Control chọn điểm chạm đầu cơ (Tip Offset)
        └── PowerBar.cs      # Thanh kéo lực đánh
```

## 4. Tối ưu Hiệu năng cho Mobile

1. **Sub-stepping thông minh (Fixed Time Step):**

   * Trong `TableManager._PhysicsProcess(double delta)`: chia nhỏ `delta` thành các bước $\Delta t = 0.0005\text{ s}$ (hoặc $0.001\text{ s}$) chỉ khi **có ít nhất 1 bi đang chuyển động**. Khi tất cả bi đứng yên, tạm dừng vòng lặp vật lý (`IsSimulationActive = false`).

2. **Đồ họa & Ánh sáng (Mobile Renderer):**

   * Tắt bóng đổ thời gian thực (dynamic shadows) cho các chi tiết nhỏ dưới bàn; chỉ bật **1 DirectionalLight3D** chính phía trên bàn.

   * Dùng **baked lightmap** hoặc texture AO (Ambient Occlusion) cho mặt nỉ và thành băng để tạo cảm giác sâu mà không tốn GPU.

   * Dùng chung `SphereMesh` và tối ưu kích thước texture bóng bi (`256x256` hoặc `512x512`).

3. **Đường ngắm (Shot Predictor):**

   * Chỉ tính toán lại quỹ đạo dự đoán khi người chơi **thay đổi góc ngắm, điểm chạm hoặc góc nâng cơ** (tránh tính lại mỗi frame khi đứng yên).

## 5. Lộ trình Phát triển (Roadmap)

### Giai đoạn 1: Core Prototype (Tuần 1–2)

* [ ] Dựng scene bàn bi-a 3D cơ bản (Renderer Mobile) + 16 quả bi.

* [ ] Viết `BallState.cs` và `PhysicsSolver.cs` hỗ trợ lăn, trượt, dừng, va chạm băng & bi cơ bản.

* [ ] Điều khiển đánh bi cái bằng chuột/cảm ứng (lực + hướng).

### Giai đoạn 2: Kỹ thuật Nâng cao (Tuần 3–4)

* [ ] Tích hợp UI `SpinPad` (chọn điểm chạm đầu cơ) và thanh chỉnh **góc nâng cơ (Elevation)**.

* [ ] Hoàn thiện thuật toán **Masse** (kiểm tra đường cong thực tế khi trượt với xoáy cực đại).

* [ ] Hoàn thiện thuật toán **Jump Shot** (bi nảy qua chướng ngại vật khi nâng cơ cao).

* [ ] Tinh chỉnh hệ số ma sát ($\mu_k, \mu_r, \mu_{ball}$), độ đàn hồi ($e_{ball}, e_{rail}, e_{table}$) cho giống đời thật.

### Giai đoạn 3: Game Feel & Luật chơi (Tuần 5–6)

* [ ] Thêm `ShotPredictor` (vẽ đường ngắm bằng `ImmediateMesh` hoặc Line 3D).

* [ ] Thêm âm thanh va chạm động (âm lượng & tần số phụ thuộc vào xung lượng va chạm).

* [ ] Hoàn thiện `RuleEngine` (chế độ 8-ball hoặc luyện tập tự do).

* [ ] Đóng gói file **APK**, test hiệu năng thực tế trên điện thoại tầm trung.

## 6. Bảng Tham số Vật lý Khởi tạo (Tham khảo Tinh chỉnh)

| Tham số | Ký hiệu | Giá trị gợi ý | Ghi chú |
| ----- | ----- | ----- | ----- |
| Bán kính bi | $R$ | `0.028575 m` | Bi Pool tiêu chuẩn (57.15 mm) |
| Khối lượng bi | $m$ | `0.17 kg` | Chuẩn 160–170 g |
| Gia tốc trọng trường | $g$ | `9.81 m/s²` | Trục `-Y` |
| Hệ số ma sát trượt (bi - nỉ) | $\mu_k$ | `0.20` | Tăng/giảm để chỉnh độ cong Masse |
| Hệ số ma sát lăn (bi - nỉ) | $\mu_r$ | `0.01 - 0.015` | Quyết định quãng đường bi trôi |
| Hệ số đàn hồi (bi - bi) | $e_{ball}$ | `0.93` | Càng gần 1 càng nảy |
| Hệ số đàn hồi (bi - băng) | $e_{rail}$ | `0.75` | Tùy độ "cứng" của băng |
| Hệ số đàn hồi (bi - mặt đá) | $e_{table}$ | `0.55` | Quyết định độ cao khi Jump Shot |
| Ma sát khi 2 bi chạm nhau | $\mu_{ball}$ | `0.05` | Tạo hiệu ứng Throw (truyền xoáy) |
