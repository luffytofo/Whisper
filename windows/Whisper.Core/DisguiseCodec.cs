using System.Text;

namespace Whisper.Core;

public enum DisguiseAnalysisKind
{
    ExplicitCiphertext,
    ExplicitInvalid,
    ImplicitCandidate,
    NotCiphertext
}

public sealed record DisguiseAnalysis(
    DisguiseAnalysisKind Kind,
    SaltedBitStream? Stream = null,
    string? ErrorReason = null);

/// <summary>
/// Unified multi-style outer disguise codec wrapping <see cref="SaltedBitStream"/>:
/// matches macOS Swift <c>DisguiseCodec</c> bit-for-bit across all 5 styles.
/// </summary>
public static class DisguiseCodec
{
    public const string TechTokenPrefix = "tk_";
    public const int MojibakeLeadCodePoint = 0x9518; // '锘'
    public const int ReplacementCodePoint = 0xFFFD;  // '\uFFFD'

    private static readonly HashSet<int> MojibakeDecorationCodePoints = new()
    {
        0xFFFD, // '\uFFFD'
        0x9518, // '锘'
        0x951F, // '锟'
        0x65A4, // '斤'
        0x62F7  // '拷'
    };

    private static readonly HashSet<int> AcceptedDotPrefixCodePoints = new()
    {
        0x00B7, // · MIDDLE DOT
        0x30FB, // ・ KATAKANA MIDDLE DOT
        0x2022, // • BULLET
        0x2219, // ∙ BULLET OPERATOR
        0x22C5  // ⋅ DOT OPERATOR
    };

    private const string Base62Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private static readonly Dictionary<byte, ulong> Base62Lookup = BuildBase62Lookup();

    /// <summary>
    /// Frozen 4,096 authentic UTF-8->GBK mojibake CJK glyphs (exact match to <c>spec/mojibake_4096.txt</c>,
    /// 100% disjoint from <c>spec/vocabulary_4096.txt</c> and {锘, 锟, 斤, 拷}).
    /// </summary>
    public const string FrozenMojibake4096String = "鋩鋪鋫鋬鋭鋮鋯鋰鋱鋲鋳鋴鋵鋶鋷鋸鋹鋺鋻鋼鋽鋾鋿錀錁錂錃錄錅錆錇錈錉洹洧洌浃浈洇洄洙洎洫浍洮洵洚浏浒浔洳涑浯涞涠浞涓涔浜浠浼浣渚淇鍊鍋鍌鍍鍎鍏鍐鍑鍒鍓鍔鍕鍖鍗鍘鍙鍚鍛鍜鍝鍞鍟鍠鍡鍢鍣鍤鍥鍦鍧鍨鍩鍫濉澧澹澶濂濡濮濞濠濯瀚瀣瀛瀹瀵灏灞宀宄宕宓宥宸甯骞搴寤寮褰寰蹇鎬鎭鎮鎯鎰鎱鎲鎳鎴鎵鎶鎷鎸鎹鎺鎻鎼鎽鎾鎿鏀鏁鏂鏃鏄鏅鏆鏇鏈鏉鏋鏌鏍妗姊妫妞妤姒妲妯姗妾娅娆姝娈姣姘姹娌娉娲娴娑娣娓婀婧婊婕娼婢婵鐎鐏鐐鐑鐒鐓鐔鐕鐖鐗鐘鐙鐚鐛鐜鐝鐞鐟鐠鐡鐢鐣鐤鐥鐦鐧鐨鐩鐪鐫鐬鐭鐮纭纰纾绀绁绂绉绋绌绐绔绗绛绠绡绨绫绮绯绱绲缍绶绺绻绾缁缂缃缇缈鑰鑱鑲鑳鑴鑵鑶鑷鑸鑹鑺鑻鑼鑽鑾鑿钀钁钂钃钄钑钖钘铇铏铓铔铚铦铻锜锠琛琚瑁瑜瑗瑕瑙瑷瑭瑾璜璎璀璁璇璋璞璨璩璐璧瓒璺韪韫韬杌杓杞杈杩閫閬閭閮閯閰閱閲閳閴閵閶閷閸閹閺閻閼閽閾閿闀闁闂闃闄闅闆闇闈闉闊闋椤棰椋椁楗棣椐楱椹楠楂楝榄楫榀榘楸椴槌榇榈槎榉楦楣楹榛榧榻榫榭鄝鄟鄠鄡鄤鄥鄦鄧鄨鄩鄪鄫鄬鄭鄮鄰鄲鄳鄴鄵鄶鄷鄸鄺鄻鄼鄽鄾鄿酀酁酂酄醼醽醾醿釀釁釂釃釄釅釆釈釋釐釒釓釔釕釖釗釘釙釚釛針釞釟釠釡釢釣釤釥鈥鈦鈧鈨鈩鈪鈫鈬鈭鈮鈯鈰鈱鈲鈳鈴鈵鈶鈷鈸鈹鈺鈻鈼鈽鈾鈿鉀鉁鉂鉃鉄鉅狻猗猓猡猊猞猝猕猢猹猥猬猸猱獐獍獗獠獬獯獾舛夥飧夤夂饣饧饨饩饪銆銇銈銉銊銋銌銍銏銐銑銒銓銔銕銖銗銘銙銚銛銜銝銞銟銠銡銢銣銤銥銦銧恪恽悖悚悭悝悃悒悌悛惬悻悱惝惘惆惚悴愠愦愕愣惴愀愎愫慊慵憬憔憧陘陙陚陜陝陞陠陣陥陦陫陭陮陯陰陱陳陸陹険陻陼陽陾陿隀隁隂隃隄隇隉隊辍辎辏辘辚軎戋戗戛戟戢戡戥戤戬臧瓯瓴瓿甏甑甓攴旮旯旰昊昙杲昃昕雬雭雮雰雱雲雴雵雸雺電雼雽雿霂霃霅霊霋霌霐霑霒霔霕霗霘霙霚霛霝霟霠搿擘耄毪毳毽毵毹氅氇氆氍氕氘氙氚氡氩氤氪氲攵敕敫牍牒牖爰虢刖肟靲靵靷靸靹靺靻靽靾靿鞀鞁鞂鞃鞄鞆鞇鞈鞉鞊鞌鞎鞏鞐鞓鞕鞖鞗鞙鞚鞛鞜鞝臁膦欤欷欹歃歆歙飑飒飓飕飙飚殳彀毂觳斐齑斓於旆旄旃旌旎旒旖炀炜韤韥韨韮韯韰韱韲韴韷韸韹韺韻韼韽韾響頀頁頂頃頄項順頇須頉頊頋頌頍頎怼恝恚恧恁恙恣悫愆愍慝憩憝懋懑戆肀聿沓泶淼矶矸砀砉砗砘砑斫砭砜顎顏顐顑顒顓顔顕顖顗願顙顚顛顜顝類顟顠顡顢顣顤顥顦顧顨顩顪顫顬顭顮睢睥睿瞍睽瞀瞌瞑瞟瞠瞰瞵瞽町畀畎畋畈畛畲畹疃罘罡罟詈罨罴罱罹羁飥飦飩飪飫飬飭飮飯飰飱飲飳飴飵飶飷飸飹飺飻飼飽飾飿餀餁餂餃餄餅餆餇铩铫铮铯铳铴铵铷铹铼铽铿锃锂锆锇锉锊锍锎锏锒锓锔锕锖锛锝锞亐亖亗亙亜亝亞亣亪亯亰亱亴亶亷亸亹亼亽亾仈仌仏仐仒仚仛仜仠仢仦仧仩仭仮仯仱仴仸仹仺仼仾伀伂伃伄伅伆伇伈伋伌伒伓伔伕伖伜伝伡伣伨伩個倎倐們倓倕倖倗倛倝倞倠倢倣値倧倫倯倰倱倲倳倴倵倶倷倸倹倻倽倿偀偁偂偄偅偆偉偊偋偍偐偑偒偓偔偖偗偘偙偛偝偞偟偠偡偢偣偤偦偧偨偩偪儉儊儌儍儎儏儐儑儓儔儕儖儗儘儙儚儛儜儝儞償儠儢儣儤儥儦儧儨儩優儫儬儭儮儯儰儱儲儳儴儵儶儷儸儹儺儻儼儽儾兂兇兊兌兎兏児兒兓兗兘兙兛剙剚剛剝剟剠剢剣剤剦剨剫剬剭剮剰剱剳剴創剶剷剸剹剺剻剼剾劀劃劄劅劆劇劉劊劋劌劍劎劏劑劒劔劕劖劗劘劙劚劜劤劥劦劧劮劯劰労劵劶劷劸効厐厑厒厓厔厖厗厙厛厜厞厠厡厤厧厪厫厬厭厯厰厱厲厳厴厵厷厸厹厺厼厽厾叀參叄叅叆叇収叏叐叒叓叕叚叜叝叞叡叢叧叴叺叾叿吀吂吅吇吋吔吘吙唨唩唫唭唲唴唵唶唸唹唺唻唽啀啂啅啇啈啋啌啍啎問啑啒啓啔啗啘啙啚啛啝啞啟啠啢啣啨啩啫啯啰啱啲啳啴啹啺啽啿喅喆喌喍喎喐喒喓喕喖喗喚喛噣噥噦噧噭噮噯噰噲噳噴噵噷噸噹噺噽噾噿嚀嚁嚂嚃嚄嚇嚈嚉嚊嚋嚌嚍嚐嚑嚒嚔嚕嚖嚗嚘嚙嚚嚛嚜嚝嚞嚟嚠嚡嚢嚤嚥嚦嚧嚨嚩嚪嚫嚬嚭嚮嚰嚱嚲嚳垁垇垈垉垊垍垎垏垐垑垔垕垖垗垘垙垚垜垝垞垟垥垨垪垬垯垰垱垳垵垶垷垹垺垻垼垽垾垿埀埁埄埅埆埇埈埉埊埌埍埐埑埓埖埗埛埜埞埡埢埣埥埦埧墍墎墏墐墑墔墕墖増墘墛墜墝墠墡墢墣墤墥墦墧墪墫墬墭墮墯墰墱墲墳墴墵墶墷墸墹墺墻墽墾墿壀壂壃壄壆壇壈壉壊壋壌壍壎壏壐壒壓壔壖壗壘壙妧妬妭妰妱妳妴妵妶妷妸妺妼妽妿姀姁姂姃姄姅姇姈姉姌姍姎姏姕姖姙姛姞姟姠姡姢姤姦姧姩姪姫姭姮姯姰姱姲姳姴姵姶姷姸姺姼姽姾娀娂娊娋娍媭媮媯媰媱媴媶媷媹媺媻媼媽媿嫀嫃嫄嫅嫆嫇嫈嫊嫋嫍嫎嫏嫐嫑嫓嫕嫗嫙嫚嫛嫝嫞嫟嫢嫤嫥嫧嫨嫪嫬嫭嫮嫯嫰嫲嫳嫴嫵嫶嫷嫸嫹嫺嫻嫼嫽嫾嫿嬀嬁寑寔寕寖寗寘寙寚寛寜寠寢寣實寧審寪寫寬寭寯寱寲寳寴寵寶寷寽対尀専尃尅將專尋尌對導尐尒尓尗尙尛尞尟尠尡尣尦尨尩尪尫尭尮尯尰尲尳尵尶崁崄崅崈崉崊崋崌崍崏崐崑崒崓崕崗崘崙崚崜崝崟崠崡崢崣崥崨崪崫崬崯崰崱崲崳崵崶崷崸崹崺崻崼崿嵀嵁嵂嵃嵄嵅嵆嵈嵉嵍嵎嵏嵐嵑嵒嵓嵔嵕嵖巰巵巶巸巹巺巻巼巿帀帄帇帉帊帋帍帎帒帓帗帞帟帠帡帢帣帤帥帨帩帪師帬帯帰帲帳帴帵帶帹帺帾帿幀幁幃幆幇幈幉幊幋幍幎幏幐幑幒幓幖幗幘幙弨弫弬弮弰弲弳弴張弶強弸弻弽弾弿彁彂彃彄彅彆彇彈彉彊彋彌彍彎彏彑彔彙彚彛彜彞彟彠彣彥彧彨彫彮彯彲彴彵彶彸彺彽彾彿徃徆徍徎徏徑従徔悁悂悅悆悇悈悊悋悎悏悐悑悓悕悗悘悙悜悞悡悢悤悥悧悩悪悮悰悳悵悶悷悹悺悽悾悿惀惁惂惃惄惇惈惉惌惍惎惏惐惒惓惔惖惗惙惛惞惡惢惣惤惥惪憖憗憘憙憚憛憜憞憟憠憡憢憣憤憥憦憪憫憭憮憯憰憱憲憳憴憵憶憸憹憺憻憼憽憿懀懁懃懄懅懆懇應懌懍懎懏懐懓懕懖懗懘懙懚懛懜懝懞懟懠懡懢懣拃拋拏拑拕拝拞拠拡拤拪拫拰拲拵拸拹拺拻挀挃挄挅挆挊挋挌挍挏挐挒挓挔挕挗挘挙挜挦挧挩挬挭挮挰挱挳挴挵挶挷挸挻挼挾挿捀捁捄捇捈捊捑捒搥搧搨搩搫搮搯搰搱搲搳搵搶搷搸搹搻搼搾摀摂摃摉摋摌摍摎摏摐摑摓摕摖摗摙摚摛摜摝摟摠摡摢摣摤摥摦摨摪摫摬摮摯摰摱摲摳摴摵摶摷摻摼摽攢攣攤攦攧攨攩攪攬攭攰攱攲攳攷攺攼攽敀敁敂敃敄敆敇敊敋敍敎敐敒敓敔敗敘敚敜敟敠敡敤敥敧敨敩敪敭敮敯敱敳敵敶數敹敺敻敼敽敾敿斀斁斂晙晛晜晝晞晠晢晣晥晧晩晪晫晬晭晱晲晳晵晸晹晻晼晽晿暀暁暃暅暆暈暉暊暋暍暎暏暐暒暓暔暕暘暙暚暛暜暞暟暠暡暢暣暤暥暦暩暪暫暬暭暯暰暱杸杹杺杻杽枀枂枃枅枆枈枊枌枍枎枏枑枒枓枔枖枙枛枟枠枡枤枦枩枬枮枱枲枴枹枺枻枼枽枾枿柀柂柅柆柇柈柉柊柋柌柍柎柕柖柗柛柟柡柣柤柦柧柨梹梺梻梼梽梾梿棁棃棄棅棆棇棈棊棌棎棏棐棑棓棔棖棗棙棛棜棝棞棟棡棢棤棥棦棧棨棩棪棫棬棭棯棲棳棴棶棷棸棻棽棾棿椀椂椃椄椆椇椈椉椊椌椏榾榿槀槂槃槄槅槆槇槈槉構槍槏槑槒槓槕槖槗様槙槚槜槝槞槡槢槣槤槥槦槧槨槩槪槫槬槮槯槰槱槳槴槵槶槷槸槹槺槻槼槾樀樁樂樃樄樅樆樇樈樉樋檧檨檪檭檮檯檰檱檲檳檴檵檶檷檸檹檺檻檼檽檾檿櫀櫁櫂櫃櫄櫅櫆櫇櫈櫉櫊櫋櫌櫍櫎櫏櫐櫑櫒櫓櫔櫕櫖櫗櫘櫙櫚櫛櫜櫝櫞櫟櫠櫡櫢櫣櫤櫥櫦櫧櫨櫩殌殎殏殐殑殔殕殗殘殙殜殝殞殟殠殢殣殤殥殦殧殨殩殫殬殭殮殯殰殱殲殶殸殹殺殻殼殽殾毀毃毄毆毇毈毉毊毌毎毐毑毘毚毜毝毞毟毠毢毣毤毥毦毧泙泚泜泝泟泤泦泧泩泬泭泲泴泹泿洀洂洃洅洆洈洉洊洍洏洐洑洓洔洕洖洘洜洝洟洠洡洢洣洤洦洨洩洬洭洯洰洴洶洷洸洺洿浀浂浄浉浌浐浕浖浗浘浛渶渷渹渻渼渽渾渿湀湁湂湅湆湇湈湉湊湋湌湏湐湑湒湕湗湙湚湜湝湞湠湡湢湣湤湥湦湧湨湩湪湬湭湯湰湱湲湳湴湵湶湷湸湹湺湻湼湽満溁溂溄溇溈潃潄潅潈潉潊潌潎潏潐潑潒潓潔潕潖潗潙潚潛潝潟潠潡潣潤潥潧潨潩潪潫潬潯潰潱潳潵潶潷潹潻潽潾潿澀澁澂澃澅澆澇澊澋澏澐澑澒澓澔澕澖澗澘瀫瀬瀭瀮瀯瀰瀱瀲瀳瀴瀶瀷瀸瀺瀻瀼瀽瀾瀿灀灁灂灃灄灅灆灇灈灉灊灋灍灎灐灑灒灓灔灕灖灗灘灙灚灛灜灝灟灠灡灢灣灤灥灦灧灨灩灪灮灱灲灳灴焵焷焸焹焺焻焼焽焾焿煀煁煂煃煄煆煇煈煉煋煍煏煐煑煒煓煔煕煖煗煘煙煚煛煝煟煠煡煢煣煥煩煪煫煬煭煯煰煱煴煵煶煷煹煻煼煾煿熀熁熂熃熅熆爛爜爞爟爠爡爢爣爤爥爦爧爩爫爭爮爯爲爳爴爺爼爾牀牁牂牃牄牅牆牉牊牋牎牏牐牑牓牔牕牗牘牚牜牞牠牣牤牥牨牪牫牬牭牰牱牳牴牶牷牸牻牼牽獉獊獋獌獎獏獑獓獔獕獖獘獙獚獛獜獝獞獟獡獢獣獤獥獦獧獨獩獪獫獮獰獱珋珌珎珒珓珔珕珖珗珘珚珛珜珝珟珡珢珣珤珦珨珪珫珬珮珯珰珱珳珴珵珶珷瑎瑏瑐瑑瑒瑓瑔瑖瑘瑝瑠瑡瑢瑣瑤瑥瑦瑧瑨瑩瑪瑫瑬瑮瑯瑱瑲瑳瑴瑵瑸瑹瑺瓈瓉瓊瓋瓌瓍瓎瓏瓐瓑瓓瓔瓕瓖瓗瓘瓙瓚瓛瓝瓟瓡瓥瓧瓨瓩瓪瓫瓬瓭瓰瓱瓲畝畞畟畠畡畢畣畤畧畨畩畫畬畭畮畯異畱畳畵當畷畺畻畼畽畾疀疁疂疄疅疇瘈瘉瘋瘍瘎瘏瘑瘒瘓瘔瘖瘚瘜瘝瘞瘡瘣瘧瘨瘬瘮瘯瘱瘲瘶瘷瘹瘺瘻瘽癁療癄皜皝皞皟皠皡皢皣皥皦皧皨皩皪皫皬皭皯皰皳皵皶皷皸皹皺皻皼皽皾盀盁盃哀癌肮眬眮眰眱眲眳眴眹眻眽眾眿睂睄睅睆睈睉睊睋睌睍睎睏睒睓睔睕睖睗睘睙睜暴悲卑笨瞼瞾矀矁矂矃矄矅矆矇矈矉矊矋矌矎矏矐矑矒矓矔矕矖矘矙矚矝矞矟矠矡矤病硛硜硞硟硠硡硢硣硤硥硦硧硨硩硯硰硱硲硳硴硵硶硸硹硺硻硽硾硿碀碁碂碃厂磤磥磦磧磩磪磫磭磮磯磰磱磳磵磶磸磹磻磼磽磾磿礀礂礃礄礆礇礈礉礊礋礌搐疮祤祦祩祪祫祬祮祰祱祲祳祴祵祶祹祻祼祽祾祿禂禃禆禇禈禉禋禌禍禎禐禑禒秬秮秱秲秳秴秵秶秷秹秺秼秾秿稁稄稅稇稈稉稊稌稏稐稑稒稓稕稖稘稙稛稜毒穩穪穫穬穭穮穯穱穲穳穵穻穼穽穾窂窅窇窉窊窋窌窎窏窐窓窔窙窚窛窞窡窢罚竴竵競竷竸竻竼竾笀笁笂笅笇笉笌笍笎笐笒笓笖笗笘笚笜笝笟笡笢笣笧笩笭腐箑箒箓箖箘箙箚箛箞箟箠箣箤箥箮箯箰箲箳箵箶箷箹箺箻箼箽箾箿節篂篃範簚簛簜簝簞簠簡簢簣簤簥簨簩簫簬簭簮簯簰簱簲簳簴簵簶簷簹簺簻簼簽簾籂骸粈粊粋粌粍粎粏粐粓粔粖粙粚粛粠粡粣粦粧粨粩粫粬粭粯粰粴粵粶粷粸粺粻猾患痪紑紒紓純紕紖紗紘紙級紛紜紝紞紟紡紣紤紥紦紨紩紪紬紭紮細紱紲紳紴紵紶疾嫉絸絹絺絻絼絽絾絿綀綁綂綃綄綅綆綇綈綉綊綋綌綍綎綏綐綑綒經綔綕綖綗綘線緛緜緝緞緟締緡緢緣緤緥緦緧編緩緪緫緬緭緮緯緰緱緲緳練緵緶緷緸緹緺痉縺縼總績縿繀繂繃繄繅繆繈繉繊繋繌繍繎繏繐繑繒繓織繕繖繗繘繙繚繛繜繝砍佷佸佹佺佽侀備傚傛傜傝傞冧冨冩冪冭冮勪勫勬勭勮勯呬呭呮呯呰呴嗕嗗嗘嗙嗚嗛囦囧囨囩囪囬堜堝堟堢堣堥変夊夋夌夎夐婁婂婃婄婅婇嬩嬪嬫嬬嬭嬮屼屽屾岀岃岄嶄嶅嶆嶇嶈嶉庝庡庢庣庤庨忎忓忔忕忚忛愪愬愭愮愯愰戜戝戞戠戣戦掍掑掓掔掕掗撲撳撴撶撹撻斾斿旀旂旇旈曚曞曟曠曡曢栦栧栨栫栬栭椾楀楁楃楄楅樹樺樻樼樿橀欎欏欐欑欒欓氫氬氭氱氳氶涗涘涙涚涜涢滀滃滄滅滆滈濅濆濇濈濊濋炰炲炴炵炶為熶熷熸熺熻熼犱犲犳犵犺犻剁堕疯奸纮纴纻纼绖绤绬绹缊缐缞缷缹缻缼缽缾缿罀罁罃罆罇罈罉罊罋罌罍罎罏罒罓羳羴羵羶羷羺羻羾翀翂翃翄翆翇翈翉翋翍翏翐翑習翓翖翗翙翚翛翜翝翞翢翣聙聛聜聝聞聟聠聡聢聣聤聥聦聧聨聫聬聭聮聯聰聲聳聴聵聶職聸聹聺聻聼聽脌脕脗脙脛脜脝脟脠脡脢脣脤脥脦脧脨脩脪脫脭脮脰脳脴脵脷脹脺脻脼脽脿膧膩膫膬膭膮膯膰膱膲膴膵";

    public static readonly Rune[] MojibakeVocabulary = BuildRunes(FrozenMojibake4096String, 4096);
    private static readonly Dictionary<int, ulong> MojibakeRuneToIndex = BuildMojibakeLookup();

    /// <summary>
    /// Frozen 256 single-scalar Emojis (exact match to <c>spec/emoji_256.txt</c>).
    /// </summary>
    public const string FrozenEmoji256String =
        "🌀🌈🌊🌙🌛🌟🌠🌰🌱🌲🌳🌴🌵🌷🌸🌹🌺🌻🌼🌽🌾🌿🍀🍁🍂🍃🍄🍅🍆🍇🍈🍉🍊🍋🍌🍍🍎🍏🍐🍑🍒🍓🍔🍕🍖🍗🍘🍙🍚🍛🍜🍝🍞🍟🍠🍡🍢🍣🍤🍥🍦🍧🍨🍩🍪🍫🍬🍭🍮🍯🍰🍱🍲🍳🍵🍶🍷🍸🍹🍺🍻🍿🎀🎁🎂🎃🎄🎆🎇🎈🎉🎊🎋🎎🎏🎐🎑🎒🎓🎠🎡🎢🎣🎤🎥🎧🎨🎩🎪🎫🎬🎭🎮🎯🎰🎱🎲🎳🎵🎶🎷🎸🎹🎺🎻🎼🎾🎿🏀🏁🏅🏆🏈🏏🏐🏑🏒🏓🐇🐈🐉🐋🐌🐎🐑🐒🐓🐔🐕🐖🐘🐙🐚🐝🐞🐟🐠🐡🐢🐣🐤🐥🐦🐧🐨🐩🐪🐫🐬🐭🐮🐯🐰🐱🐲🐳🐴🐵🐶🐷🐸🐹🐺🐻🐼🐾👀👑👒👓👕👖👗👜👝👞👟💎💐💓💕💖💗💙💚💛💜💝💡💤💧💨💫💬💭💰📅📌📎📕📖📗📘📙📚📝📦📷🔍🔑🔔🔥🔭🔮😀😁😂😃😄😅😆😇😉😊😋😌😍😎😏😘😚😜😝😸😹😺";

    public static readonly Rune[] EmojiVocabulary = BuildRunes(FrozenEmoji256String, 256);
    private static readonly Dictionary<int, byte> EmojiRuneToByte = BuildEmojiLookup();

    private static Dictionary<byte, ulong> BuildBase62Lookup()
    {
        var map = new Dictionary<byte, ulong>(62);
        for (int i = 0; i < Base62Alphabet.Length; i++)
        {
            map[(byte)Base62Alphabet[i]] = (ulong)i;
        }
        return map;
    }

    private static Rune[] BuildRunes(string s, int capacity)
    {
        var list = new List<Rune>(capacity);
        foreach (Rune r in s.EnumerateRunes())
        {
            list.Add(r);
        }
        return list.ToArray();
    }

    private static Dictionary<int, ulong> BuildMojibakeLookup()
    {
        var map = new Dictionary<int, ulong>(MojibakeVocabulary.Length);
        for (int i = 0; i < MojibakeVocabulary.Length; i++)
        {
            map[MojibakeVocabulary[i].Value] = (ulong)i;
        }
        return map;
    }

    private static Dictionary<int, byte> BuildEmojiLookup()
    {
        var map = new Dictionary<int, byte>(256);
        for (int i = 0; i < EmojiVocabulary.Length; i++)
        {
            map[EmojiVocabulary[i].Value] = (byte)i;
        }
        return map;
    }

    public static bool TryGetMojibakeSymbol(Rune rune, out ulong symbol) =>
        MojibakeRuneToIndex.TryGetValue(rune.Value, out symbol);

    public static bool IsEmojiTableCodePoint(int codePoint) => EmojiRuneToByte.ContainsKey(codePoint);

    public static byte[] PackMaskedBytes(SaltedBitStream stream)
    {
        byte[] mask = SaltedCrypto.PublicMaskStream(stream.Nonce, stream.CiphertextAndTag.Length);
        byte[] raw = new byte[stream.Nonce.Length + stream.CiphertextAndTag.Length];
        Buffer.BlockCopy(stream.Nonce, 0, raw, 0, stream.Nonce.Length);
        for (int i = 0; i < stream.CiphertextAndTag.Length; i++)
        {
            raw[stream.Nonce.Length + i] = (byte)(stream.CiphertextAndTag[i] ^ mask[i]);
        }
        return raw;
    }

    public static SaltedBitStream UnpackMaskedBytes(ReadOnlySpan<byte> raw)
    {
        const int minLen = SaltedCrypto.NonceLength + SaltedCrypto.MinimumCiphertextLength + SaltedCrypto.TagLength; // 36 bytes
        if (raw.Length < minLen)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.TruncatedData);

        int ctAndTagLen = raw.Length - SaltedCrypto.NonceLength;
        int ctLen = ctAndTagLen - SaltedCrypto.TagLength;
        if (ctLen < SaltedCrypto.MinimumCiphertextLength || ctLen % SaltedCrypto.BlockAlignment != 0)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.TruncatedData);

        byte[] nonce = raw[..SaltedCrypto.NonceLength].ToArray();
        byte[] mask = SaltedCrypto.PublicMaskStream(nonce, ctAndTagLen);
        byte[] ctAndTag = new byte[ctAndTagLen];
        for (int i = 0; i < ctAndTagLen; i++)
        {
            ctAndTag[i] = (byte)(raw[SaltedCrypto.NonceLength + i] ^ mask[i]);
        }
        return new SaltedBitStream(nonce, ctAndTag);
    }

    public static string Encode(SaltedBitStream stream, EncodingStyle style)
    {
        switch (style)
        {
            case EncodingStyle.HanziDot:
                return HanziCodec.Encode(stream, includePrefix: true);

            case EncodingStyle.HanziStealth:
                return HanziCodec.Encode(stream, includePrefix: false);

            case EncodingStyle.Mojibake:
            {
                List<ulong> symbols = SaltedCrypto.PackToSymbols(stream, HanziCodec.BitsPerHanzi);
                var sb = new StringBuilder(symbols.Count + 20);
                sb.Append("锘\uFFFD");
                byte[] nonceBytes = stream.Nonce;
                int stepIdx = 0;
                int run = 0;
                int sepCount = 0;
                int kjkSlot = 1 + (nonceBytes[10] % 3);
                int nextGap = 3 + (nonceBytes[0] % 3);

                for (int i = 0; i < symbols.Count; i++)
                {
                    sb.Append(MojibakeVocabulary[(int)(symbols[i] & 0xFFFUL)].ToString());
                    run++;
                    if (i < symbols.Count - 1 && run >= nextGap)
                    {
                        if (sepCount == kjkSlot)
                        {
                            sb.Append("\uFFFD锟斤拷\uFFFD\uFFFD");
                        }
                        else if (((nonceBytes[stepIdx % nonceBytes.Length] >> 3) & 1) == 1)
                        {
                            sb.Append("\uFFFD\uFFFD");
                        }
                        else
                        {
                            sb.Append('\uFFFD');
                        }
                        sepCount++;
                        run = 0;
                        stepIdx++;
                        nextGap = 3 + (nonceBytes[stepIdx % nonceBytes.Length] % 3);
                    }
                }
                sb.Append('\uFFFD');
                if ((nonceBytes[^1] & 1) == 1)
                {
                    sb.Append('\uFFFD');
                }
                return sb.ToString();
            }

            case EncodingStyle.TechToken:
            {
                byte[] raw = PackMaskedBytes(stream);
                return EncodeTechToken(raw);
            }

            case EncodingStyle.Emoji:
            {
                byte[] raw = PackMaskedBytes(stream);
                var sb = new StringBuilder(raw.Length * 2);
                foreach (byte b in raw)
                {
                    sb.Append(EmojiVocabulary[b].ToString());
                }
                return sb.ToString();
            }

            default:
                return HanziCodec.Encode(stream, includePrefix: true);
        }
    }

    public static DisguiseAnalysis Analyze(string text)
    {
        var scalars = new List<Rune>(text.Length);
        foreach (Rune r in text.EnumerateRunes())
        {
            int v = r.Value;
            if (Rune.IsWhiteSpace(r) || v == '\r' || v == '\n' || v == 0xFE0F || v == 0x200B || v == 0xFEFF)
            {
                continue;
            }
            scalars.Add(r);
        }

        if (scalars.Count == 0)
            return new DisguiseAnalysis(DisguiseAnalysisKind.NotCiphertext);

        Rune first = scalars[0];

        // 1. Explicit `·` dot-prefixed 4096-Hanzi
        if (AcceptedDotPrefixCodePoints.Contains(first.Value))
        {
            int bodyCount = scalars.Count - 1;
            if (bodyCount < HanziCodec.MinimumHanziCount)
            {
                return new DisguiseAnalysis(
                    DisguiseAnalysisKind.ExplicitInvalid,
                    ErrorReason: "内容未选中完整（字数过短），请完整选中后再试");
            }

            var symbols = new List<ulong>(bodyCount);
            for (int i = 1; i < scalars.Count; i++)
            {
                if (!HanziCodec.TryGetSymbol(scalars[i], out ulong idx))
                {
                    return new DisguiseAnalysis(
                        DisguiseAnalysisKind.ExplicitInvalid,
                        ErrorReason: $"选中区域包含多余字符「{scalars[i]}」，请只选中转换后的汉字部分");
                }
                symbols.Add(idx);
            }

            try
            {
                SaltedBitStream stream = SaltedCrypto.UnpackFromSymbols(symbols, HanziCodec.BitsPerHanzi);
                return new DisguiseAnalysis(DisguiseAnalysisKind.ExplicitCiphertext, Stream: stream);
            }
            catch (WhisperCryptoException ex)
            {
                return new DisguiseAnalysis(DisguiseAnalysisKind.ExplicitInvalid, ErrorReason: ex.Message);
            }
        }

        // 2. Authentic UTF-8->GBK Mojibake (`锘\uFFFD...锟斤拷...\uFFFD` or pure mojibake_4096 slice)
        bool hasReplacement = false;
        bool allMojibakeTable = scalars.Count >= HanziCodec.MinimumHanziCount;
        foreach (Rune r in scalars)
        {
            if (r.Value == ReplacementCodePoint)
            {
                hasReplacement = true;
            }
            if (allMojibakeTable && !MojibakeRuneToIndex.ContainsKey(r.Value) && !MojibakeDecorationCodePoints.Contains(r.Value))
            {
                allMojibakeTable = false;
            }
        }

        if (hasReplacement || first.Value == MojibakeLeadCodePoint || allMojibakeTable)
        {
            bool hasExplicitHeader = scalars.Count >= 2
                && scalars[0].Value == MojibakeLeadCodePoint
                && scalars[1].Value == ReplacementCodePoint;

            // Pass A: primary frozen mojibake_4096 vocabulary
            var mojSymbols = new List<ulong>(scalars.Count);
            Rune? mojStray = null;
            foreach (Rune r in scalars)
            {
                if (MojibakeDecorationCodePoints.Contains(r.Value))
                {
                    continue;
                }
                if (MojibakeRuneToIndex.TryGetValue(r.Value, out ulong idx))
                {
                    mojSymbols.Add(idx);
                }
                else
                {
                    mojStray = r;
                    break;
                }
            }

            if (!mojStray.HasValue)
            {
                if (mojSymbols.Count < HanziCodec.MinimumHanziCount)
                {
                    return new DisguiseAnalysis(
                        DisguiseAnalysisKind.ExplicitInvalid,
                        ErrorReason: "乱码密文未选中完整（字数过短），请完整选中后再试");
                }

                try
                {
                    SaltedBitStream stream = SaltedCrypto.UnpackFromSymbols(mojSymbols, HanziCodec.BitsPerHanzi);
                    return new DisguiseAnalysis(DisguiseAnalysisKind.ExplicitCiphertext, Stream: stream);
                }
                catch
                {
                    return new DisguiseAnalysis(
                        DisguiseAnalysisKind.ExplicitInvalid,
                        ErrorReason: "乱码密文未选中完整，请确认首尾字符没有漏选");
                }
            }

            // Pass B: fallback for legacy vocabulary_4096 + U+FFFD mojibake
            var legacySymbols = new List<ulong>(scalars.Count);
            bool legacyAllValid = true;
            foreach (Rune r in scalars)
            {
                if (r.Value == ReplacementCodePoint || r.Value == MojibakeLeadCodePoint)
                {
                    continue;
                }
                if (HanziCodec.TryGetSymbol(r, out ulong idx))
                {
                    legacySymbols.Add(idx);
                }
                else
                {
                    legacyAllValid = false;
                    break;
                }
            }

            if (legacyAllValid)
            {
                if (legacySymbols.Count < HanziCodec.MinimumHanziCount)
                {
                    return new DisguiseAnalysis(
                        DisguiseAnalysisKind.ExplicitInvalid,
                        ErrorReason: "乱码密文未选中完整（字数过短），请完整选中后再试");
                }

                try
                {
                    SaltedBitStream stream = SaltedCrypto.UnpackFromSymbols(legacySymbols, HanziCodec.BitsPerHanzi);
                    return new DisguiseAnalysis(DisguiseAnalysisKind.ExplicitCiphertext, Stream: stream);
                }
                catch
                {
                    return new DisguiseAnalysis(
                        DisguiseAnalysisKind.ExplicitInvalid,
                        ErrorReason: "乱码密文未选中完整，请确认首尾字符没有漏选");
                }
            }

            if (hasExplicitHeader && mojStray.HasValue)
            {
                return new DisguiseAnalysis(
                    DisguiseAnalysisKind.ExplicitInvalid,
                    ErrorReason: $"选中区域包含多余字符「{mojStray.Value}」，请只选中乱码密文部分");
            }
            return new DisguiseAnalysis(DisguiseAnalysisKind.NotCiphertext);
        }

        // 3. Tech Token (`tk_<base62>`)
        if (scalars.Count >= 4 && scalars[0].Value == 't' && scalars[1].Value == 'k' && scalars[2].Value == '_')
        {
            bool allBase62 = true;
            for (int i = 3; i < scalars.Count; i++)
            {
                int v = scalars[i].Value;
                if (v >= 128 || !Base62Lookup.ContainsKey((byte)v))
                {
                    allBase62 = false;
                    break;
                }
            }

            if (allBase62)
            {
                int bodyLen = scalars.Count - 3;
                if (bodyLen < 16)
                    return new DisguiseAnalysis(DisguiseAnalysisKind.NotCiphertext);

                if (bodyLen < 50 || (bodyLen - 6) % 11 != 0)
                {
                    return new DisguiseAnalysis(
                        DisguiseAnalysisKind.ExplicitInvalid,
                        ErrorReason: "Token 密文未选中完整，请双击整段全选后再试");
                }

                try
                {
                    byte[] bodyAscii = new byte[bodyLen];
                    for (int i = 0; i < bodyLen; i++)
                    {
                        bodyAscii[i] = (byte)scalars[3 + i].Value;
                    }
                    byte[] raw = DecodeTechTokenBody(bodyAscii);
                    SaltedBitStream stream = UnpackMaskedBytes(raw);
                    return new DisguiseAnalysis(DisguiseAnalysisKind.ExplicitCiphertext, Stream: stream);
                }
                catch
                {
                    return new DisguiseAnalysis(
                        DisguiseAnalysisKind.ExplicitInvalid,
                        ErrorReason: "Token 密文格式已损坏或未选中完整");
                }
            }
        }

        // 4. Frozen 256-Emoji stream (`raw = nonce(12B) || maskedCtAndTag`, length 36, 44, 52, ...)
        if (scalars.Count >= 30)
        {
            bool allEmoji = true;
            for (int i = 0; i < scalars.Count; i++)
            {
                if (!EmojiRuneToByte.ContainsKey(scalars[i].Value))
                {
                    allEmoji = false;
                    break;
                }
            }

            if (allEmoji)
            {
                if (scalars.Count < 36 || (scalars.Count - 28) % 8 != 0)
                {
                    return new DisguiseAnalysis(
                        DisguiseAnalysisKind.ExplicitInvalid,
                        ErrorReason: "表情密文未选中完整，请确认首尾表情没有漏选");
                }

                try
                {
                    byte[] raw = new byte[scalars.Count];
                    for (int i = 0; i < scalars.Count; i++)
                    {
                        raw[i] = EmojiRuneToByte[scalars[i].Value];
                    }
                    SaltedBitStream stream = UnpackMaskedBytes(raw);
                    return new DisguiseAnalysis(DisguiseAnalysisKind.ExplicitCiphertext, Stream: stream);
                }
                catch
                {
                    return new DisguiseAnalysis(
                        DisguiseAnalysisKind.ExplicitInvalid,
                        ErrorReason: "表情密文未选中完整，请确认首尾表情没有漏选");
                }
            }
        }

        // 5. Implicit stealth no-dot 4096-Hanzi
        if (scalars.Count >= HanziCodec.MinimumHanziCount)
        {
            var symbols = new List<ulong>(scalars.Count);
            bool allValid = true;
            foreach (Rune r in scalars)
            {
                if (!HanziCodec.TryGetSymbol(r, out ulong idx))
                {
                    allValid = false;
                    break;
                }
                symbols.Add(idx);
            }
            if (allValid)
            {
                try
                {
                    SaltedBitStream stream = SaltedCrypto.UnpackFromSymbols(symbols, HanziCodec.BitsPerHanzi);
                    return new DisguiseAnalysis(DisguiseAnalysisKind.ImplicitCandidate, Stream: stream);
                }
                catch
                {
                    // Fall through to NotCiphertext
                }
            }
        }

        return new DisguiseAnalysis(DisguiseAnalysisKind.NotCiphertext);
    }

    private static string EncodeTechToken(byte[] raw)
    {
        int fullBlocks = (raw.Length - 4) / 8;
        var sb = new StringBuilder(3 + fullBlocks * 11 + 6);
        sb.Append(TechTokenPrefix);
        Span<char> chars = stackalloc char[11];

        for (int blockIdx = 0; blockIdx < fullBlocks; blockIdx++)
        {
            int offset = blockIdx * 8;
            ulong value = 0;
            for (int j = 0; j < 8; j++)
            {
                value = (value << 8) | raw[offset + j];
            }
            WriteBase62(value, 11, chars);
            sb.Append(chars);
        }

        int tailOffset = fullBlocks * 8;
        ulong tailValue = 0;
        for (int j = 0; j < 4; j++)
        {
            tailValue = (tailValue << 8) | raw[tailOffset + j];
        }
        WriteBase62(tailValue, 6, chars[..6]);
        sb.Append(chars[..6]);
        return sb.ToString();
    }

    private static void WriteBase62(ulong value, int digitCount, Span<char> dest)
    {
        ulong v = value;
        for (int i = digitCount - 1; i >= 0; i--)
        {
            int rem = (int)(v % 62UL);
            dest[i] = Base62Alphabet[rem];
            v /= 62UL;
        }
    }

    private static byte[] DecodeTechTokenBody(ReadOnlySpan<byte> body)
    {
        if (body.Length < 50 || (body.Length - 6) % 11 != 0)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.TruncatedData);

        int fullBlocks = (body.Length - 6) / 11;
        byte[] raw = new byte[fullBlocks * 8 + 4];

        for (int blockIdx = 0; blockIdx < fullBlocks; blockIdx++)
        {
            int start = blockIdx * 11;
            ulong value = 0;
            for (int j = 0; j < 11; j++)
            {
                if (!Base62Lookup.TryGetValue(body[start + j], out ulong digit))
                    throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidHeader);
                if (value > (ulong.MaxValue - digit) / 62UL)
                    throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidHeader);
                value = value * 62UL + digit;
            }
            int outOffset = blockIdx * 8;
            for (int j = 0; j < 8; j++)
            {
                raw[outOffset + j] = (byte)((value >> (56 - j * 8)) & 0xFF);
            }
        }

        int tailStart = fullBlocks * 11;
        ulong tailValue = 0;
        for (int j = 0; j < 6; j++)
        {
            if (!Base62Lookup.TryGetValue(body[tailStart + j], out ulong digit))
                throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidHeader);
            tailValue = tailValue * 62UL + digit;
        }
        if (tailValue > uint.MaxValue)
            throw new WhisperCryptoException(WhisperCryptoErrorCode.InvalidHeader);

        int tailOut = fullBlocks * 8;
        for (int j = 0; j < 4; j++)
        {
            raw[tailOut + j] = (byte)((tailValue >> (24 - j * 8)) & 0xFF);
        }
        return raw;
    }
}
