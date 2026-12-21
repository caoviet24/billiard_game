using System;

namespace Billiards.Physics
{
    /// <summary>
    /// Functional category of a billiard cue stick.
    /// </summary>
    public enum CueCategory : byte
    {
        Play = 0,
        Break = 1,
        Jump = 2
    }

    /// <summary>
    /// Immutable physical and gameplay specification for a single billiard cue stick.
    /// Pure C# (no Godot dependencies).
    /// </summary>
    public readonly struct CueSpec
    {
        public readonly int Id;
        public readonly string Name;
        public readonly CueCategory Category;
        public readonly float MaxPower;
        public readonly float MaxTipOffsetFraction;
        public readonly float CueMass;
        public readonly float TipRestitution;
        public readonly float AimPreviewSeconds;
        public readonly float PowerFactor;
        public readonly float SpinFactor;
        public readonly float DeflectionFactor;
        public readonly string Description;

        public CueSpec(
            int id,
            string name,
            CueCategory category,
            float maxPower,
            float cueMass,
            float tipRestitution,
            float aimPreviewSeconds,
            float powerFactor,
            float spinFactor,
            float deflectionFactor,
            string description)
        {
            Id = id;
            Name = name;
            Category = category;
            MaxPower = maxPower;
            CueMass = cueMass;
            TipRestitution = tipRestitution;
            AimPreviewSeconds = aimPreviewSeconds;
            PowerFactor = powerFactor;
            SpinFactor = spinFactor;
            DeflectionFactor = deflectionFactor;
            MaxTipOffsetFraction = MathF.Min(0.70f, TableSpec.MiscueLimitFraction * spinFactor);
            Description = description;
        }
    }

    /// <summary>
    /// Catalog of 10 distinct billiard cues across Play (Cơ đánh), Break (Cơ phá), and Jump (Cơ nhảy) categories.
    /// </summary>
    public static class CueCatalog
    {
        public static readonly CueSpec[] All = new CueSpec[]
        {
            // Play cues (4)
            new CueSpec(
                id: 0,
                name: "Cơ Đánh Tiêu Chuẩn",
                category: CueCategory.Play,
                maxPower: 6.5f,
                cueMass: TableSpec.CueMass,
                tipRestitution: TableSpec.CueTipRestitution,
                aimPreviewSeconds: 1.4f,
                powerFactor: 1.00f,
                spinFactor: 1.00f,
                deflectionFactor: 0.05f,
                description: "Cân bằng lực đánh, độ xoáy và tầm ngắm cho mọi thế bi."),
            new CueSpec(
                id: 1,
                name: "Cơ Đánh Chính Xác",
                category: CueCategory.Play,
                maxPower: 6.2f,
                cueMass: 0.52f,
                tipRestitution: 0.74f,
                aimPreviewSeconds: 2.0f,
                powerFactor: 0.96f,
                spinFactor: 1.05f,
                deflectionFactor: 0.025f,
                description: "Đường ngắm dài và độ bạt cực thấp, tối ưu cho cú cắt bi chính xác."),
            new CueSpec(
                id: 2,
                name: "Cơ Đánh Xoáy Masse",
                category: CueCategory.Play,
                maxPower: 6.8f,
                cueMass: 0.55f,
                tipRestitution: 0.76f,
                aimPreviewSeconds: 1.6f,
                powerFactor: 1.02f,
                spinFactor: 1.25f,
                deflectionFactor: 0.06f,
                description: "Đầu cơ bám phấn cực đại, mở rộng giới hạn tẹt cơ cho Draw và Masse cong."),
            new CueSpec(
                id: 3,
                name: "Cơ Đánh Pro Carbon",
                category: CueCategory.Play,
                maxPower: 7.4f,
                cueMass: 0.53f,
                tipRestitution: 0.78f,
                aimPreviewSeconds: 2.2f,
                powerFactor: 1.12f,
                spinFactor: 1.18f,
                deflectionFactor: 0.02f,
                description: "Ngọn carbon cao cấp: lực mạnh, xoáy cao, độ bạt thấp nhất và tầm ngắm xa."),

            // Break cues (3)
            new CueSpec(
                id: 4,
                name: "Cơ Phá Lực Nhẹ",
                category: CueCategory.Break,
                maxPower: 8.5f,
                cueMass: 0.58f,
                tipRestitution: 0.82f,
                aimPreviewSeconds: 1.0f,
                powerFactor: 1.15f,
                spinFactor: 0.88f,
                deflectionFactor: 0.07f,
                description: "Cơ phá dễ kiểm soát bi cái, truyền lực tốt khi khai cuộc."),
            new CueSpec(
                id: 5,
                name: "Cơ Phá Tiêu Chuẩn",
                category: CueCategory.Break,
                maxPower: 9.8f,
                cueMass: 0.63f,
                tipRestitution: 0.85f,
                aimPreviewSeconds: 0.9f,
                powerFactor: 1.22f,
                spinFactor: 0.84f,
                deflectionFactor: 0.085f,
                description: "Trọng lượng nặng và đầu cơ cứng giúp tách bi mục tiêu mạnh mẽ."),
            new CueSpec(
                id: 6,
                name: "Cơ Phá Sấm Sét",
                category: CueCategory.Break,
                maxPower: 11.2f,
                cueMass: 0.68f,
                tipRestitution: 0.88f,
                aimPreviewSeconds: 0.8f,
                powerFactor: 1.30f,
                spinFactor: 0.80f,
                deflectionFactor: 0.10f,
                description: "Sức phá cực đại với hệ số lực cao nhất cho cú đề-pa uy lực."),

            // Jump cues (3)
            new CueSpec(
                id: 7,
                name: "Cơ Nhảy Cơ Bản",
                category: CueCategory.Jump,
                maxPower: 7.5f,
                cueMass: 0.34f,
                tipRestitution: 0.84f,
                aimPreviewSeconds: 1.1f,
                powerFactor: 1.05f,
                spinFactor: 0.90f,
                deflectionFactor: 0.06f,
                description: "Thân nhẹ giúp bật bi cái qua bi chắn ở khoảng cách trung bình."),
            new CueSpec(
                id: 8,
                name: "Cơ Nhảy Phenolic",
                category: CueCategory.Jump,
                maxPower: 8.4f,
                cueMass: 0.30f,
                tipRestitution: 0.88f,
                aimPreviewSeconds: 1.2f,
                powerFactor: 1.14f,
                spinFactor: 0.92f,
                deflectionFactor: 0.05f,
                description: "Đầu phenolic siêu cứng tăng lực bật khi nhảy bi góc 25°–65°."),
            new CueSpec(
                id: 9,
                name: "Cơ Nhảy Siêu Bật",
                category: CueCategory.Jump,
                maxPower: 9.2f,
                cueMass: 0.27f,
                tipRestitution: 0.92f,
                aimPreviewSeconds: 1.3f,
                powerFactor: 1.24f,
                spinFactor: 0.95f,
                deflectionFactor: 0.04f,
                description: "Trọng lượng siêu nhẹ kết hợp lực bật tối đa cho cú nhảy bi cự ly gần.")
        };

        /// <summary>
        /// Default balanced Play cue.
        /// </summary>
        public static CueSpec Default => All[0];

        /// <summary>
        /// Returns the cue matching <paramref name="id"/>, or <see cref="Default"/> if not found.
        /// </summary>
        public static CueSpec GetById(int id)
        {
            if (id >= 0 && id < All.Length && All[id].Id == id)
            {
                return All[id];
            }

            for (int i = 0; i < All.Length; i++)
            {
                if (All[i].Id == id)
                {
                    return All[i];
                }
            }

            return Default;
        }
    }
}
