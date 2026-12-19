using System;
using System.Collections.Generic;

namespace Endfield.Plugin;

internal sealed record BakedPool(string PoolName, string PoolType, string[] Up6Ids, string[]? LimitedUpIds);

internal static class GachaPoolTable
{
    internal static readonly Dictionary<string, BakedPool> Pools = new(StringComparer.Ordinal)
    {
        ["joint_1_2_2"] = new("辉光庆典", "extra", ["chr_0016_laevat", "chr_0013_aglina", "chr_0025_ardelia", "chr_0029_pograni"], ["chr_0016_laevat"]),
        ["rerun_chr_aglina"] = new("致每一个飘游之愿", "rerun", ["chr_0013_aglina"], null),
        ["rerun_chr_tangtang"] = new("祖泉的新流", "rerun", ["chr_0027_tangtang"], null),
        ["rerun_chr_yvonne"] = new("绚丽异彩", "rerun", ["chr_0017_yvonne"], null),
        ["rerun_wpn_aglina"] = new("飘行申领", "rerun", ["wpn_funnel_0011"], null),
        ["rerun_wpn_tangtang"] = new("细枝申领", "rerun", ["wpn_pistol_0011"], null),
        ["rerun_wpn_yvonne"] = new("点绘申领", "rerun", ["wpn_pistol_0010"], null),
        ["special_1_0_1"] = new("熔火灼痕", "special", ["chr_0016_laevat"], null),
        ["special_1_0_2"] = new("热烈色彩", "special", ["chr_0017_yvonne"], null),
        ["special_1_0_3"] = new("轻飘飘的信使", "special", ["chr_0013_aglina"], null),
        ["special_1_1_1"] = new("河流的女儿", "special", ["chr_0027_tangtang"], null),
        ["special_1_1_2"] = new("狼珀", "special", ["chr_0028_wulfa"], null),
        ["special_1_2_1"] = new("春雷动，万物生", "special", ["chr_0030_zhuangfy"], null),
        ["special_1_3_1"] = new("拳出无悔", "special", ["chr_0031_mifu"], null),
        ["special_1_3_2"] = new("逐罪者", "special", ["chr_0033_camille"], null),
        ["special_1_4_1"] = new("临渊望北", "special", ["chr_0032_lizhiyan"], null),
        ["special_1_4_2"] = new("晨星于此闪耀", "special", ["chr_0035_liino"], null),
        ["special_1_5_1"] = new("冬猎", "special", ["chr_0034_typhoea"], null),
        ["special_1_6_1"] = new("万物更新", "special", ["chr_0036_jsspsi"], null),
        ["special_1_6_2"] = new("烟火邀星河", "special", ["chr_0037_minghe"], null),
        ["special_1_7_1"] = new("锻砧、行囊与蜜糖", "special", ["chr_0040_sweetpie"], null),
        ["weaponbox_1_6_1"] = new("篆玉申领", "normal", ["wpn_claym_0018"], null),
        ["weaponbox_1_6_2"] = new("月映申领", "normal", ["wpn_sword_0025"], null),
        ["weaponbox_1_7_1"] = new("恣游申领", "normal", ["wpn_lance_0017"], null),
        ["weaponbox_constant_1"] = new("坚冰申领", "normal", ["wpn_claym_0013"], null),
        ["weaponbox_constant_2"] = new("星声申领", "normal", ["wpn_funnel_0013"], null),
        ["weaponbox_constant_3"] = new("远途申领", "normal", ["wpn_sword_0016"], null),
        ["weaponbox_constant_4"] = new("崇山申领", "normal", ["wpn_lance_0012"], null),
        ["weaponbox_constant_5"] = new("雷鸣申领", "normal", ["wpn_claym_0007"], null),
        ["weponbox_1_0_1"] = new("熔铸申领", "", ["wpn_sword_0006"], null),
        ["weponbox_1_0_2"] = new("绘涂申领", "", ["wpn_pistol_0010"], null),
        ["weponbox_1_0_3"] = new("迅行申领", "", ["wpn_funnel_0011"], null),
        ["weponbox_1_1_1"] = new("新芽申领", "", ["wpn_pistol_0011"], null),
        ["weponbox_1_1_2"] = new("绯珀申领", "", ["wpn_sword_0022"], null),
        ["weponbox_1_2_1"] = new("行舟申领", "", ["wpn_funnel_0015"], null),
        ["weponbox_1_2_2"] = new("熔灼申领", "", ["wpn_sword_0006"], null),
        ["weponbox_1_2_3"] = new("疾行申领", "", ["wpn_funnel_0011"], null),
        ["weponbox_1_3_1"] = new("绛结申领", "", ["wpn_claym_0017"], null),
        ["weponbox_1_3_2"] = new("染赤申领", "", ["wpn_lance_0015"], null),
        ["weponbox_1_4_1"] = new("军列申领", "normal", ["wpn_funnel_0016"], null),
        ["weponbox_1_4_2"] = new("明曜申领", "normal", ["wpn_lance_0014"], null),
        ["weponbox_1_5_1"] = new("幽寒申领", "normal", ["wpn_funnel_0019"], null),
    };
}
