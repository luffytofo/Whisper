using System.Text;

namespace Whisper.Core;

public enum HanziDecodeAnalysisKind
{
    ExplicitDotComplete,
    ExplicitDotInvalid,
    ImplicitNoDotCandidate,
    NotCiphertext
}

public sealed record HanziDecodeAnalysis(
    HanziDecodeAnalysisKind Kind,
    IReadOnlyList<ulong>? Symbols = null,
    string? ErrorReason = null);

/// <summary>
/// Pure Hanzi obfuscation codec (<c>·</c> or stealth no-dot + 12-bit frozen 4096 full-Hanzi lookup).
/// The vocabulary matches <c>spec/vocabulary_4096.txt</c> bit-for-bit with zero OS encoding dependencies.
/// </summary>
public static class HanziCodec
{
    public const int BitsPerHanzi = 12;
    public const int MinimumHanziCount = 25;
    public static readonly Rune PrimaryPrefix = new(0x00B7); // '·'

    private static readonly HashSet<int> AcceptedDotPrefixes = new()
    {
        0x00B7, // · MIDDLE DOT
        0x30FB, // ・ KATAKANA MIDDLE DOT
        0x2022, // • BULLET
        0x2219, // ∙ BULLET OPERATOR
        0x22C5  // ⋅ DOT OPERATOR
    };

    public static readonly HashSet<int> ExcludedRadicals = CreateRuneSet(
        "丨亅丿乛乚丶亠丷冖冫凵刂勹匚匸卩厂厶又囗夂夊宀巛廴廾弋彐彡彳" +
        "忄扌氵灬爫爿犭疒癶礻糹纟罒耂艹虍衤讠辶阝钅飠饣髟鬯鬲亍丌兀丐" +
        "廿卅丕亘孬噩禺乇爻卮囟胤馗睾鼗亟鼐乜乩亓芈孛啬嘏仄厍厝厣厥厮靥" +
        "赝叵匦匮匾赜卣刈刎刭刳刿剀剌剞剡剜蒯剽劂劁劐劓罔亻仃仉仂仨仡仫" +
        "仞伛仳伢佤仵伥伧伉伫佞佧攸佚佝佟佗伲伽佶佴侑侉侃侏佾佻侪佼侬侔" +
        "俦俨俪俅俚俣俜俑俟俸倩偌俳倬倏倮倭俾倜倌倥倨偾偃偕偈偎偬偻傥傧" +
        "傩傺僖儆僭僬僦僮儇儋仝氽佘佥俎龠汆籴兮巽黉馘冁夔匍訇匐凫夙兕兖" +
        "亳衮袤亵脔裒禀嬴蠃羸冱冽冼凇冢冥讦讧讪讴讵讷诂诃诋诏诎诒诓诔诖" +
        "诘诙诜诟诠诤诨诩诮诰诳诶诹诼诿谀谂谄谇谌谏谑谒谔谕谖谙谛谘谝谟" +
        "谠谡谥谧谪谫谮谯谲谳谵谶卺阢阡阱阪阽阼陂陉陔陟陧陬陲陴隈隍隗隰");

    public static readonly HashSet<int> ExcludedUnpleasant = CreateRuneSet(
        "死尸尿屎屁臭脏病痛癌毒杀砍血鬼魔妖坟墓丧哭惨残废蠢傻笨疯癫狂怒恨怨骂贼盗" +
        "骗诈赌娼妓奸淫贱丑恶凶灾祸罪罚狱囚刑枪炮炸毁灭亡虏谎患瘤剁窜颤脓疮疥癣痔" +
        "痢瘫瘸瞎聋哑痞匪寇屠戮毙殴揍捅割刺斩绞葬棺骸骷髅腐烂霉腥臊秽污粪溺痰呕泻" +
        "瘟疫疟疾痪痉挛搐肿溃疤痕悲哀凄怖悚愤仇嫉诅咒敲勒索偷抢劫贿赂贪堕猥亵卑鄙" +
        "肮陋邪狠忍暴躁愚拙懒懦虚伪狡猾阴辣酷虐折磨摧绝孤寂荒凋枯朽衰沦赌毒娼妓匪");

    public const string FrozenVocabularyString =
        "啊阿埃挨哎唉皑蔼矮艾碍爱隘鞍氨安俺按暗岸胺案昂盎凹敖熬翱袄傲奥懊澳芭捌扒叭吧笆八巴拔跋靶把耙坝霸罢爸白柏百摆佰败拜稗斑班搬扳般颁板版扮拌伴瓣半办绊邦帮梆榜膀绑棒磅蚌镑傍谤苞胞包褒剥薄雹保堡饱宝抱报豹鲍爆杯碑北辈背贝钡倍狈备惫焙被奔苯本崩绷甭泵蹦迸逼鼻比笔彼碧蓖蔽毕毖币庇痹闭敝弊必辟壁臂避陛鞭边编贬扁便变卞辨辩辫遍标彪膘表鳖憋别瘪彬斌濒滨宾摈兵冰柄丙秉饼炳并玻菠播拨钵波博勃搏铂箔伯帛舶脖膊渤泊驳捕卜哺补埠不布步簿部擦猜裁材才财睬踩采彩菜蔡餐参蚕惭灿苍舱仓沧藏操糙槽曹草厕策侧册测层蹭插叉茬茶查碴搽察岔差诧拆柴豺搀掺蝉馋谗缠铲产阐昌猖场尝常长偿肠敞畅唱倡超抄钞朝嘲潮巢吵炒车扯撤掣彻澈郴臣辰尘晨忱沉陈趁衬撑称城橙成呈乘程惩澄诚承逞骋秤吃痴持匙池迟弛驰耻齿侈尺赤翅斥炽充冲虫崇宠抽酬畴踌稠愁筹绸瞅初出橱厨躇锄雏滁除楚础储矗触处揣川穿椽传船喘串窗幢床闯创吹炊捶锤垂春椿醇唇淳纯戳绰疵茨磁雌辞慈瓷词此赐次聪葱囱匆从丛凑粗醋簇促蹿篡崔催脆瘁粹淬翠村存寸磋撮搓措挫错搭达答瘩打大呆歹傣戴带殆代贷袋待逮怠耽担丹单郸掸胆旦氮但惮淡诞弹蛋当挡党荡档刀捣蹈倒岛祷导到稻悼道德得的蹬灯登等瞪凳邓堤低滴迪敌笛狄涤翟嫡抵底地蒂第帝弟递缔颠掂滇碘点典靛垫电佃甸店惦奠淀殿碉叼雕刁掉吊钓调跌爹碟蝶迭谍叠丁盯叮钉顶鼎锭定订丢东冬董懂动栋侗恫冻洞兜抖斗陡豆逗痘都督犊独读堵睹杜镀肚度渡妒端短锻段断缎堆兑队对墩吨蹲敦顿囤钝盾遁掇哆多夺垛躲朵跺舵惰蛾峨鹅俄额讹娥厄扼遏鄂饿恩而儿耳尔饵洱二贰发筏伐乏阀法珐藩帆番翻樊矾钒繁凡烦反返范贩犯饭泛坊芳方肪房防妨仿访纺放菲非啡飞肥诽吠肺沸费芬酚吩氛分纷焚汾粉奋份忿丰封枫蜂峰锋风烽逢冯缝讽奉凤佛否夫敷肤孵扶拂辐幅氟符伏俘服浮涪福袱弗甫抚辅俯釜斧脯腑府赴副覆赋复傅付阜父腹负富讣附妇缚咐噶嘎该改概钙盖溉干甘杆柑竿肝赶感秆敢赣冈刚钢缸肛纲岗港杠篙皋高膏羔糕搞镐稿告哥歌搁戈鸽胳疙革葛格蛤阁隔铬个各给根跟耕更庚羹埂耿梗工攻功恭龚供躬公宫弓巩汞拱贡共钩勾沟苟狗垢构购够辜菇咕箍估沽姑鼓古蛊骨谷股故顾固雇刮瓜剐寡挂褂乖拐怪关官冠观管馆罐惯灌贯光广逛瑰规圭硅归龟闺轨诡癸桂柜跪贵刽辊滚棍锅郭国果裹过哈孩海氦亥害骇酣憨邯韩含涵寒函喊罕翰撼捍旱憾悍焊汗汉夯杭航壕嚎豪毫郝好耗号浩呵喝荷菏核禾和何合盒貉阂河涸赫褐鹤贺嘿黑很哼亨横衡恒轰哄烘虹鸿洪宏弘红喉侯猴吼厚候后呼乎忽瑚壶葫胡蝴狐糊湖弧虎唬护互沪户花哗华滑画划化话槐徊怀淮坏欢环桓还缓换唤豢焕涣宦幻慌黄磺蝗簧皇凰惶煌晃幌恍灰挥辉徽恢蛔回悔慧卉惠晦会烩汇讳诲绘荤昏婚魂浑混豁活伙火获或惑霍货击圾基机畸稽积箕肌饥迹激讥鸡姬绩缉吉极棘辑籍集及急汲即级挤几脊己蓟技冀季伎祭剂悸济寄计记既忌际继纪嘉枷夹佳家加荚颊贾甲钾假稼价架驾嫁歼监坚尖笺间煎兼肩艰缄茧检柬碱硷拣捡简俭剪减荐槛鉴践见键箭件健舰剑饯渐溅涧建僵姜将浆江疆蒋桨奖讲匠酱降蕉椒礁焦胶交郊浇骄娇嚼搅铰矫侥脚角饺缴剿教酵轿较叫窖揭接皆秸街阶截节桔杰捷睫竭洁结解姐戒藉芥界借介诫届巾筋斤金今津襟紧锦仅谨进靳晋禁近烬浸尽劲荆兢茎睛晶鲸京惊精粳经井警景颈静境敬镜径靖竟竞净炯窘揪究纠玖韭久灸九酒厩救旧臼舅咎就疚鞠拘狙疽居驹菊局咀矩举沮聚拒据巨具距踞锯俱句惧炬剧捐鹃娟倦眷卷绢撅攫抉掘倔爵觉决诀均菌钧军君峻俊竣浚郡骏喀咖卡咯开揩楷凯慨刊堪勘坎看康慷糠扛抗亢炕考拷烤靠坷苛柯棵磕颗科壳咳可渴克刻客课肯啃垦恳坑吭空恐孔控抠口扣窟苦库裤夸垮挎跨胯块筷侩快宽款匡筐框矿眶旷况亏盔岿窥葵奎魁傀馈愧坤昆捆困括扩廓阔垃拉喇蜡腊啦莱来赖蓝婪栏拦篮阑兰澜谰揽览缆滥琅榔狼廊郎朗浪捞劳牢老佬姥酪烙涝乐雷镭蕾磊累儡垒擂肋类泪棱楞冷厘梨犁黎篱狸离漓理李里鲤礼莉荔吏栗丽厉励砾历利傈例俐立粒沥隶力璃哩俩联莲连镰廉怜涟帘敛脸链恋炼练粮凉梁粱良两辆量晾亮谅撩聊僚疗燎寥辽潦了撂镣廖料列裂烈劣猎琳林磷霖临邻鳞淋凛赁吝拎玲菱零龄铃伶羚凌灵陵岭领另令溜琉榴硫馏留刘流柳六龙咙笼窿隆垄拢陇楼娄搂篓漏芦卢颅庐炉掳卤鲁麓碌露路鹿潞禄录陆驴吕铝侣旅履屡缕虑氯律率滤绿峦孪滦卵乱掠略抡轮伦仑纶论萝螺罗逻锣箩骡裸落洛骆络妈麻玛码蚂马嘛吗埋买麦卖迈脉瞒馒蛮满蔓曼慢漫谩芒茫盲氓忙莽猫茅锚毛矛铆卯茂冒帽貌贸么玫枚梅酶煤没眉媒镁每美昧寐妹媚门闷们萌蒙檬盟锰猛梦孟眯醚靡糜迷谜弥米秘觅泌蜜密幂棉眠绵冕免勉娩缅面苗描瞄藐秒渺庙妙蔑民抿皿敏悯闽明螟鸣铭名命谬摸摹蘑模膜摩抹末莫墨默沫漠寞陌谋牟某拇牡亩姆母暮幕募慕木目睦牧穆拿哪呐钠那娜纳氖乃奶耐奈南男难囊挠脑恼闹淖呢馁内嫩能妮霓倪泥尼拟你匿腻逆蔫拈年碾撵捻念娘酿鸟捏聂孽啮镊镍涅您柠狞凝宁拧泞牛扭钮纽浓农弄奴努女暖挪糯诺哦欧鸥藕偶沤啪趴爬帕怕琶拍排牌徘湃派攀潘盘磐盼畔判叛乓庞旁耪胖抛咆刨袍跑泡呸胚培裴赔陪配佩沛喷盆砰抨烹澎彭蓬棚硼篷膨朋鹏捧碰坯砒霹批披劈琵毗啤脾疲皮匹僻譬篇偏片飘漂瓢票撇瞥拼频贫品聘乒坪苹萍平凭瓶评屏坡泼颇婆破魄迫粕剖扑铺仆莆葡菩蒲埔朴圃普浦谱曝瀑期欺栖戚妻七漆柒沏其棋奇歧畦崎脐齐旗祈祁骑起岂乞企启契砌器气迄弃汽泣讫掐恰洽牵扦钎铅千迁签仟谦乾黔钱钳前潜遣浅谴堑嵌欠歉呛腔羌墙蔷强橇锹悄桥瞧乔侨巧鞘撬翘峭俏窍切茄且怯窃钦侵亲秦琴勤芹擒禽寝沁青轻氢倾卿清擎晴氰情顷请庆琼穷秋丘邱球求酋泅趋区蛆曲躯屈驱渠取娶龋趣去圈颧权醛泉全痊拳犬券劝缺炔却鹊榷确雀裙群然燃冉染瓤壤攘嚷让饶扰绕惹热壬仁人韧任认刃妊纫扔仍日戎茸蓉荣融熔溶容绒冗揉柔肉茹蠕儒孺如辱乳汝入褥软阮蕊瑞锐闰润若弱撒洒萨腮鳃塞赛三叁伞散桑嗓搔骚扫嫂瑟色涩森僧莎砂刹沙纱啥煞筛晒珊苫杉山删煽衫闪陕擅赡膳善汕扇缮墒伤商赏晌上尚裳梢捎稍烧芍勺韶少哨邵绍奢赊蛇舌舍赦摄射慑涉社设砷申呻伸身深娠绅神沈审婶甚肾慎渗声生甥牲升绳省盛剩胜圣师失狮施湿诗虱十石拾时什食蚀实识史矢使驶始式示士世柿事拭誓逝势是嗜噬适仕侍释饰氏市恃室视试收手首守寿授售受瘦兽蔬枢梳殊抒输叔舒淑疏书赎孰熟薯暑曙署蜀黍鼠属术述树束戍竖墅庶数漱恕刷耍摔甩帅栓拴霜双爽谁水睡税吮瞬顺舜说硕朔烁斯撕嘶思私司丝肆寺嗣四伺似饲巳松耸怂颂送宋讼诵搜艘擞嗽苏酥俗素速粟僳塑溯宿诉肃酸蒜算虽隋随绥髓碎岁穗遂隧祟孙损笋蓑梭唆缩琐锁所塌他它她塔獭挞蹋踏胎苔抬台泰酞太态汰坍摊滩坛檀潭谭谈坦毯袒碳探叹炭汤塘搪堂棠膛唐糖倘躺淌趟烫掏涛滔绦萄桃逃淘陶讨套特藤腾疼誊梯剔踢锑提题蹄啼体替嚏惕涕剃屉天添填田甜恬舔腆挑条迢眺跳贴铁帖厅听烃汀廷停亭庭挺艇通桐酮瞳同铜彤童桶筒统投头透凸秃突图徒途涂土吐兔湍团推颓腿蜕褪退吞屯臀拖托脱鸵陀驮驼椭妥拓唾挖哇蛙洼娃瓦袜歪外豌弯湾玩顽丸烷完碗挽晚皖惋宛婉万腕汪王枉网往旺望忘妄威巍微危韦违桅围唯惟为潍维苇萎委伟尾纬未蔚味畏胃喂魏位渭谓尉慰卫温蚊文闻纹吻稳紊问嗡翁瓮挝蜗涡窝我斡卧握沃巫呜钨乌诬屋无芜梧吾吴毋武五捂午舞伍侮坞戊雾晤物勿务悟误昔熙析西硒矽晰嘻吸锡牺稀息希悉膝夕惜熄烯溪汐犀檄袭席习媳喜铣洗系隙戏细虾匣霞辖暇峡侠狭下厦夏吓掀锨先仙鲜纤咸贤衔舷闲涎弦嫌显险现献县腺馅羡宪陷限线相厢镶香箱襄湘乡翔祥详想响享项巷橡像向象萧硝霄削哮嚣销消宵淆晓小孝校肖啸笑效楔些歇蝎鞋协挟携斜胁谐写械卸蟹懈泄谢屑薪芯锌欣辛新忻心信衅星猩惺兴型形邢行醒幸杏性姓兄胸匈汹雄熊休修羞嗅锈秀袖绣墟戌需嘘须徐许蓄酗叙旭序畜恤絮婿绪续轩喧宣悬旋玄选眩绚靴薛学穴雪勋熏循旬询寻驯巡殉汛训讯逊迅压押鸦鸭呀丫芽牙蚜崖衙涯雅亚讶焉咽阉烟淹盐严研蜒岩延言颜阎炎沿奄掩眼衍演艳堰燕厌砚雁唁彦焰宴谚验殃央鸯秧杨扬佯疡羊洋阳氧仰痒养样漾邀腰瑶摇尧遥窑谣姚咬舀药要耀椰噎耶爷野冶也页掖业叶曳腋夜液一壹医揖铱依伊衣颐夷遗移仪胰疑沂宜姨彝椅蚁倚已乙矣以艺抑易邑屹亿役臆逸肄亦裔意毅忆义益溢诣议谊译异翼翌绎茵荫因殷音姻吟银寅饮尹引隐印英樱婴鹰应缨莹萤营荧蝇迎赢盈影颖硬映哟拥佣臃痈庸雍踊蛹咏泳涌永恿勇用幽优悠忧尤由邮铀犹油游酉有友右佑釉诱幼迂淤于盂榆虞舆余俞逾鱼愉渝渔隅予娱雨与屿禹宇语羽玉域芋郁吁遇喻峪御愈欲育誉浴寓裕预豫驭鸳渊冤元垣袁原援辕园员圆猿源缘远苑愿院曰约越跃钥岳粤月悦阅耘云郧匀陨允运蕴酝晕韵孕匝砸杂栽哉宰载再在咱攒暂赞赃遭糟凿藻枣早澡蚤噪造皂灶燥责择则泽怎增憎曾赠扎喳渣札轧铡闸眨栅榨咋乍摘斋宅窄债寨瞻毡詹粘沾盏辗崭展蘸栈占战站湛绽樟章彰漳张掌涨杖丈帐账仗胀瘴障招昭找沼赵照罩兆肇召遮哲蛰辙者锗蔗这浙珍斟真甄砧臻贞针侦枕疹诊震振镇阵蒸挣睁征狰争怔整拯正政帧症郑证芝枝支吱蜘知肢脂汁之织职直植殖执值侄址指止趾只旨纸志挚掷至致置帜峙制智秩稚质炙滞治窒中盅忠钟衷终种重仲众舟周州洲诌粥轴肘帚皱宙昼骤珠株蛛朱猪诸诛逐竹烛煮拄瞩嘱主著柱助蛀贮铸筑住注祝驻抓爪拽专砖转撰赚篆桩庄装妆撞壮状椎锥追赘坠缀谆准捉卓桌琢茁酌啄着灼浊兹咨资姿滋淄孜紫仔籽滓子自渍字鬃棕踪宗综总纵邹走奏租足卒族祖阻组钻纂嘴醉最尊遵昨左佐柞做作坐座堋堍埽埭堀堞堙塄堠塥塬墁墉墚墀馨鼙懿艽艿芏芊芨芄芎芑芗芙芫芸芾芰苈苊苣芘芷芮苋苌苁芩芴芡芪芟苄苎芤苡茉苷苤茏茇苜苴苒苘茌苻苓茑茚茆茔茕苠苕茜荑荛荜茈莒茼茴茱莛荞茯荏荇荃荟荀茗荠茭茺茳荦荥荨茛荩荬荪荭荮莰荸莳莴莠莪莓莜莅荼莶莩荽莸荻莘莞莨莺莼菁萁菥菘堇萘萋菝菽菖萜萸萑萆菔菟萏萃菸菹菪菅菀萦菰菡葜葑葚葙葳蒇蒈葺蒉葸萼葆葩葶蒌蒎萱葭蓁蓍蓐蓦蒽蓓蓊蒿蒺蓠蒡蒹蒴蒗蓥蓣蔌甍蔸蓰蔹蔟蔺蕖蔻蓿蓼蕙蕈蕨蕤蕞蕺瞢蕃蕲蕻薤薨薇薏蕹薮薜薅薹薷薰藓藁藜藿蘧蘅蘩蘖蘼弈夼奁耷奕奚奘匏尢尥尬尴扪抟抻拊拚拗拮挢拶挹捋捃掭揶捱捺掎掴捭掬掊捩掮掼揲揸揠揿揄揞揎摒揆掾摅摁搋搛搠搌搦搡摞撄摭撖摺撷撸撙撺擀擐擗擤擢攉攥攮忒甙弑卟叱叽叩叨叻吒吖吆呋呒呓呔呖呃吡呗呙吣吲咂咔呷呱呤咚咛咄呶呦咝哐咭哂咴哒咧咦哓哔呲咣哕咻咿哌哙哚哜咩咪咤哝哏哞唛哧唠哽唔哳唢唣唏唑唧唪啧喏喵啉啭啁啕唿啐唼唷啖啵啶啷唳唰啜喋嗒喃喱喹喈喁喟啾嗖喑啻嗟喽喾喔喙嗪嗷嗉嘟嗑嗫嗬嗔嗦嗝嗄嗯嗥嗲嗳嗌嗍嗨嗵嗤辔嘞嘈嘌嘁嘤嘣嗾嘀嘧嘭噘嘹噗嘬噍噢噙噜噌噔嚆噤噱噫噻噼嚅嚓嚯囔囝囡囵囫囹囿圄圊圉圜帏帙帔帑帱帻帼帷幄幔幛幞幡岌屺岍岐岖岈岘岙岑岚岜岵岢岽岬岫岱岣峁岷峄峒峤峋峥崂崃崧崦崮崤崞崆崛嵘崾崴崽嵬";

    public static readonly Rune[] Vocabulary = BuildVocabulary();
    private static readonly Dictionary<int, ulong> RuneToIndex = BuildLookup();

    public static bool TryGetSymbol(Rune rune, out ulong symbol) =>
        RuneToIndex.TryGetValue(rune.Value, out symbol);

    private static HashSet<int> CreateRuneSet(string s)
    {
        var set = new HashSet<int>();
        foreach (Rune r in s.EnumerateRunes()) set.Add(r.Value);
        return set;
    }

    private static Rune[] BuildVocabulary()
    {
        var list = new List<Rune>(4096);
        foreach (Rune r in FrozenVocabularyString.EnumerateRunes()) list.Add(r);
        return list.ToArray();
    }

    private static Dictionary<int, ulong> BuildLookup()
    {
        var map = new Dictionary<int, ulong>(Vocabulary.Length);
        for (int i = 0; i < Vocabulary.Length; i++)
        {
            map[Vocabulary[i].Value] = (ulong)i;
        }
        return map;
    }

    public static string Encode(SaltedBitStream stream, bool includePrefix = true)
    {
        List<ulong> symbols = SaltedCrypto.PackToSymbols(stream, BitsPerHanzi);
        var sb = new StringBuilder((includePrefix ? 1 : 0) + symbols.Count);
        if (includePrefix)
        {
            sb.Append(PrimaryPrefix.ToString());
        }
        foreach (ulong sym in symbols)
        {
            sb.Append(Vocabulary[(int)(sym & 0xFFFUL)].ToString());
        }
        return sb.ToString();
    }

    public static HanziDecodeAnalysis Analyze(string text)
    {
        var compact = new List<Rune>(text.Length);
        foreach (Rune r in text.EnumerateRunes())
        {
            if (!Rune.IsWhiteSpace(r) && r.Value != '\r' && r.Value != '\n')
            {
                compact.Add(r);
            }
        }

        if (compact.Count == 0)
            return new HanziDecodeAnalysis(HanziDecodeAnalysisKind.NotCiphertext);

        if (AcceptedDotPrefixes.Contains(compact[0].Value))
        {
            int bodyCount = compact.Count - 1;
            if (bodyCount < MinimumHanziCount)
            {
                return new HanziDecodeAnalysis(
                    HanziDecodeAnalysisKind.ExplicitDotInvalid,
                    ErrorReason: "内容未选中完整（字数过短），请完整选中后再试");
            }

            var symbols = new List<ulong>(bodyCount);
            for (int i = 1; i < compact.Count; i++)
            {
                if (!RuneToIndex.TryGetValue(compact[i].Value, out ulong idx))
                {
                    return new HanziDecodeAnalysis(
                        HanziDecodeAnalysisKind.ExplicitDotInvalid,
                        ErrorReason: $"选中区域包含多余字符「{compact[i]}」，请只选中转换后的汉字部分");
                }
                symbols.Add(idx);
            }
            return new HanziDecodeAnalysis(HanziDecodeAnalysisKind.ExplicitDotComplete, Symbols: symbols);
        }

        if (compact.Count >= MinimumHanziCount)
        {
            var symbols = new List<ulong>(compact.Count);
            foreach (Rune r in compact)
            {
                if (!RuneToIndex.TryGetValue(r.Value, out ulong idx))
                {
                    return new HanziDecodeAnalysis(HanziDecodeAnalysisKind.NotCiphertext);
                }
                symbols.Add(idx);
            }
            return new HanziDecodeAnalysis(HanziDecodeAnalysisKind.ImplicitNoDotCandidate, Symbols: symbols);
        }

        return new HanziDecodeAnalysis(HanziDecodeAnalysisKind.NotCiphertext);
    }
}
