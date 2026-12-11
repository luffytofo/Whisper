import Foundation

public enum DisguiseAnalysis: Equatable {
    /// Explicit disguise envelope (`·` Hanzi, `U+FFFD` mojibake, `tk_` token, or 256-Emoji stream)
    /// already unpacked into a candidate `SaltedBitStream`.
    case explicitCiphertext(SaltedBitStream)
    /// Recognizable disguise envelope that is truncated or contains stray non-alphabet characters.
    case explicitInvalid(String)
    /// Unprefixed stealth 4096-Hanzi stream (`>= 25` chars) — decrypts silently or falls back to plaintext.
    case implicitCandidate(SaltedBitStream)
    /// Ordinary plaintext to be encrypted.
    case notCiphertext
}

/// Unified multi-style outer disguise codec wrapping `SaltedBitStream`:
/// - `hanziDot`: `·` + 4096-Hanzi (12 bits/char, min 26 chars)
/// - `hanziStealth`: 4096-Hanzi without prefix (12 bits/char, min 25 chars)
/// - `mojibake`: `锘\u{FFFD}` + authentic UTF-8->GBK 4096 mojibake table interleaved with `锟斤拷` & single/double `\u{FFFD}`
/// - `techToken`: `tk_` + block Base62 over masked packet bytes (min 53 ASCII chars, double-click selectable)
/// - `emoji`: 1 byte -> 1 frozen single-scalar Emoji (min 36 Emojis, zero bloat)
public enum DisguiseCodec {
    public static let techTokenPrefix = "tk_"
    public static let mojibakeLeadScalar: UInt32 = 0x9518 // '锘'
    public static let replacementScalar: UInt32 = 0xFFFD  // '\u{FFFD}'

    private static let mojibakeDecorationScalars: Set<UInt32> = [
        0xFFFD, // '\u{FFFD}'
        0x9518, // '锘'
        0x951F, // '锟'
        0x65A4, // '斤'
        0x62F7  // '拷'
    ]

    private static let acceptedDotPrefixScalars: Set<UInt32> = [
        0x00B7, // · MIDDLE DOT
        0x30FB, // ・ KATAKANA MIDDLE DOT
        0x2022, // • BULLET
        0x2219, // ∙ BULLET OPERATOR
        0x22C5  // ⋅ DOT OPERATOR
    ]

    private static let base62Alphabet: [UInt8] = Array("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz".utf8)
    private static let base62Lookup: [UInt8: UInt64] = {
        var map: [UInt8: UInt64] = [:]
        for (idx, b) in base62Alphabet.enumerated() {
            map[b] = UInt64(idx)
        }
        return map
    }()

    /// Frozen 4,096 authentic UTF-8->GBK mojibake CJK glyphs (exact match to `spec/mojibake_4096.txt`,
    /// 100% disjoint from `spec/vocabulary_4096.txt` and `{锘, 锟, 斤, 拷}`).
    public static let frozenMojibake4096String: String = "鋩鋪鋫鋬鋭鋮鋯鋰鋱鋲鋳鋴鋵鋶鋷鋸鋹鋺鋻鋼鋽鋾鋿錀錁錂錃錄錅錆錇錈錉洹洧洌浃浈洇洄洙洎洫浍洮洵洚浏浒浔洳涑浯涞涠浞涓涔浜浠浼浣渚淇鍊鍋鍌鍍鍎鍏鍐鍑鍒鍓鍔鍕鍖鍗鍘鍙鍚鍛鍜鍝鍞鍟鍠鍡鍢鍣鍤鍥鍦鍧鍨鍩鍫濉澧澹澶濂濡濮濞濠濯瀚瀣瀛瀹瀵灏灞宀宄宕宓宥宸甯骞搴寤寮褰寰蹇鎬鎭鎮鎯鎰鎱鎲鎳鎴鎵鎶鎷鎸鎹鎺鎻鎼鎽鎾鎿鏀鏁鏂鏃鏄鏅鏆鏇鏈鏉鏋鏌鏍妗姊妫妞妤姒妲妯姗妾娅娆姝娈姣姘姹娌娉娲娴娑娣娓婀婧婊婕娼婢婵鐎鐏鐐鐑鐒鐓鐔鐕鐖鐗鐘鐙鐚鐛鐜鐝鐞鐟鐠鐡鐢鐣鐤鐥鐦鐧鐨鐩鐪鐫鐬鐭鐮纭纰纾绀绁绂绉绋绌绐绔绗绛绠绡绨绫绮绯绱绲缍绶绺绻绾缁缂缃缇缈鑰鑱鑲鑳鑴鑵鑶鑷鑸鑹鑺鑻鑼鑽鑾鑿钀钁钂钃钄钑钖钘铇铏铓铔铚铦铻锜锠琛琚瑁瑜瑗瑕瑙瑷瑭瑾璜璎璀璁璇璋璞璨璩璐璧瓒璺韪韫韬杌杓杞杈杩閫閬閭閮閯閰閱閲閳閴閵閶閷閸閹閺閻閼閽閾閿闀闁闂闃闄闅闆闇闈闉闊闋椤棰椋椁楗棣椐楱椹楠楂楝榄楫榀榘楸椴槌榇榈槎榉楦楣楹榛榧榻榫榭鄝鄟鄠鄡鄤鄥鄦鄧鄨鄩鄪鄫鄬鄭鄮鄰鄲鄳鄴鄵鄶鄷鄸鄺鄻鄼鄽鄾鄿酀酁酂酄醼醽醾醿釀釁釂釃釄釅釆釈釋釐釒釓釔釕釖釗釘釙釚釛針釞釟釠釡釢釣釤釥鈥鈦鈧鈨鈩鈪鈫鈬鈭鈮鈯鈰鈱鈲鈳鈴鈵鈶鈷鈸鈹鈺鈻鈼鈽鈾鈿鉀鉁鉂鉃鉄鉅狻猗猓猡猊猞猝猕猢猹猥猬猸猱獐獍獗獠獬獯獾舛夥飧夤夂饣饧饨饩饪銆銇銈銉銊銋銌銍銏銐銑銒銓銔銕銖銗銘銙銚銛銜銝銞銟銠銡銢銣銤銥銦銧恪恽悖悚悭悝悃悒悌悛惬悻悱惝惘惆惚悴愠愦愕愣惴愀愎愫慊慵憬憔憧陘陙陚陜陝陞陠陣陥陦陫陭陮陯陰陱陳陸陹険陻陼陽陾陿隀隁隂隃隄隇隉隊辍辎辏辘辚軎戋戗戛戟戢戡戥戤戬臧瓯瓴瓿甏甑甓攴旮旯旰昊昙杲昃昕雬雭雮雰雱雲雴雵雸雺電雼雽雿霂霃霅霊霋霌霐霑霒霔霕霗霘霙霚霛霝霟霠搿擘耄毪毳毽毵毹氅氇氆氍氕氘氙氚氡氩氤氪氲攵敕敫牍牒牖爰虢刖肟靲靵靷靸靹靺靻靽靾靿鞀鞁鞂鞃鞄鞆鞇鞈鞉鞊鞌鞎鞏鞐鞓鞕鞖鞗鞙鞚鞛鞜鞝臁膦欤欷欹歃歆歙飑飒飓飕飙飚殳彀毂觳斐齑斓於旆旄旃旌旎旒旖炀炜韤韥韨韮韯韰韱韲韴韷韸韹韺韻韼韽韾響頀頁頂頃頄項順頇須頉頊頋頌頍頎怼恝恚恧恁恙恣悫愆愍慝憩憝懋懑戆肀聿沓泶淼矶矸砀砉砗砘砑斫砭砜顎顏顐顑顒顓顔顕顖顗願顙顚顛顜顝類顟顠顡顢顣顤顥顦顧顨顩顪顫顬顭顮睢睥睿瞍睽瞀瞌瞑瞟瞠瞰瞵瞽町畀畎畋畈畛畲畹疃罘罡罟詈罨罴罱罹羁飥飦飩飪飫飬飭飮飯飰飱飲飳飴飵飶飷飸飹飺飻飼飽飾飿餀餁餂餃餄餅餆餇铩铫铮铯铳铴铵铷铹铼铽铿锃锂锆锇锉锊锍锎锏锒锓锔锕锖锛锝锞亐亖亗亙亜亝亞亣亪亯亰亱亴亶亷亸亹亼亽亾仈仌仏仐仒仚仛仜仠仢仦仧仩仭仮仯仱仴仸仹仺仼仾伀伂伃伄伅伆伇伈伋伌伒伓伔伕伖伜伝伡伣伨伩個倎倐們倓倕倖倗倛倝倞倠倢倣値倧倫倯倰倱倲倳倴倵倶倷倸倹倻倽倿偀偁偂偄偅偆偉偊偋偍偐偑偒偓偔偖偗偘偙偛偝偞偟偠偡偢偣偤偦偧偨偩偪儉儊儌儍儎儏儐儑儓儔儕儖儗儘儙儚儛儜儝儞償儠儢儣儤儥儦儧儨儩優儫儬儭儮儯儰儱儲儳儴儵儶儷儸儹儺儻儼儽儾兂兇兊兌兎兏児兒兓兗兘兙兛剙剚剛剝剟剠剢剣剤剦剨剫剬剭剮剰剱剳剴創剶剷剸剹剺剻剼剾劀劃劄劅劆劇劉劊劋劌劍劎劏劑劒劔劕劖劗劘劙劚劜劤劥劦劧劮劯劰労劵劶劷劸効厐厑厒厓厔厖厗厙厛厜厞厠厡厤厧厪厫厬厭厯厰厱厲厳厴厵厷厸厹厺厼厽厾叀參叄叅叆叇収叏叐叒叓叕叚叜叝叞叡叢叧叴叺叾叿吀吂吅吇吋吔吘吙唨唩唫唭唲唴唵唶唸唹唺唻唽啀啂啅啇啈啋啌啍啎問啑啒啓啔啗啘啙啚啛啝啞啟啠啢啣啨啩啫啯啰啱啲啳啴啹啺啽啿喅喆喌喍喎喐喒喓喕喖喗喚喛噣噥噦噧噭噮噯噰噲噳噴噵噷噸噹噺噽噾噿嚀嚁嚂嚃嚄嚇嚈嚉嚊嚋嚌嚍嚐嚑嚒嚔嚕嚖嚗嚘嚙嚚嚛嚜嚝嚞嚟嚠嚡嚢嚤嚥嚦嚧嚨嚩嚪嚫嚬嚭嚮嚰嚱嚲嚳垁垇垈垉垊垍垎垏垐垑垔垕垖垗垘垙垚垜垝垞垟垥垨垪垬垯垰垱垳垵垶垷垹垺垻垼垽垾垿埀埁埄埅埆埇埈埉埊埌埍埐埑埓埖埗埛埜埞埡埢埣埥埦埧墍墎墏墐墑墔墕墖増墘墛墜墝墠墡墢墣墤墥墦墧墪墫墬墭墮墯墰墱墲墳墴墵墶墷墸墹墺墻墽墾墿壀壂壃壄壆壇壈壉壊壋壌壍壎壏壐壒壓壔壖壗壘壙妧妬妭妰妱妳妴妵妶妷妸妺妼妽妿姀姁姂姃姄姅姇姈姉姌姍姎姏姕姖姙姛姞姟姠姡姢姤姦姧姩姪姫姭姮姯姰姱姲姳姴姵姶姷姸姺姼姽姾娀娂娊娋娍媭媮媯媰媱媴媶媷媹媺媻媼媽媿嫀嫃嫄嫅嫆嫇嫈嫊嫋嫍嫎嫏嫐嫑嫓嫕嫗嫙嫚嫛嫝嫞嫟嫢嫤嫥嫧嫨嫪嫬嫭嫮嫯嫰嫲嫳嫴嫵嫶嫷嫸嫹嫺嫻嫼嫽嫾嫿嬀嬁寑寔寕寖寗寘寙寚寛寜寠寢寣實寧審寪寫寬寭寯寱寲寳寴寵寶寷寽対尀専尃尅將專尋尌對導尐尒尓尗尙尛尞尟尠尡尣尦尨尩尪尫尭尮尯尰尲尳尵尶崁崄崅崈崉崊崋崌崍崏崐崑崒崓崕崗崘崙崚崜崝崟崠崡崢崣崥崨崪崫崬崯崰崱崲崳崵崶崷崸崹崺崻崼崿嵀嵁嵂嵃嵄嵅嵆嵈嵉嵍嵎嵏嵐嵑嵒嵓嵔嵕嵖巰巵巶巸巹巺巻巼巿帀帄帇帉帊帋帍帎帒帓帗帞帟帠帡帢帣帤帥帨帩帪師帬帯帰帲帳帴帵帶帹帺帾帿幀幁幃幆幇幈幉幊幋幍幎幏幐幑幒幓幖幗幘幙弨弫弬弮弰弲弳弴張弶強弸弻弽弾弿彁彂彃彄彅彆彇彈彉彊彋彌彍彎彏彑彔彙彚彛彜彞彟彠彣彥彧彨彫彮彯彲彴彵彶彸彺彽彾彿徃徆徍徎徏徑従徔悁悂悅悆悇悈悊悋悎悏悐悑悓悕悗悘悙悜悞悡悢悤悥悧悩悪悮悰悳悵悶悷悹悺悽悾悿惀惁惂惃惄惇惈惉惌惍惎惏惐惒惓惔惖惗惙惛惞惡惢惣惤惥惪憖憗憘憙憚憛憜憞憟憠憡憢憣憤憥憦憪憫憭憮憯憰憱憲憳憴憵憶憸憹憺憻憼憽憿懀懁懃懄懅懆懇應懌懍懎懏懐懓懕懖懗懘懙懚懛懜懝懞懟懠懡懢懣拃拋拏拑拕拝拞拠拡拤拪拫拰拲拵拸拹拺拻挀挃挄挅挆挊挋挌挍挏挐挒挓挔挕挗挘挙挜挦挧挩挬挭挮挰挱挳挴挵挶挷挸挻挼挾挿捀捁捄捇捈捊捑捒搥搧搨搩搫搮搯搰搱搲搳搵搶搷搸搹搻搼搾摀摂摃摉摋摌摍摎摏摐摑摓摕摖摗摙摚摛摜摝摟摠摡摢摣摤摥摦摨摪摫摬摮摯摰摱摲摳摴摵摶摷摻摼摽攢攣攤攦攧攨攩攪攬攭攰攱攲攳攷攺攼攽敀敁敂敃敄敆敇敊敋敍敎敐敒敓敔敗敘敚敜敟敠敡敤敥敧敨敩敪敭敮敯敱敳敵敶數敹敺敻敼敽敾敿斀斁斂晙晛晜晝晞晠晢晣晥晧晩晪晫晬晭晱晲晳晵晸晹晻晼晽晿暀暁暃暅暆暈暉暊暋暍暎暏暐暒暓暔暕暘暙暚暛暜暞暟暠暡暢暣暤暥暦暩暪暫暬暭暯暰暱杸杹杺杻杽枀枂枃枅枆枈枊枌枍枎枏枑枒枓枔枖枙枛枟枠枡枤枦枩枬枮枱枲枴枹枺枻枼枽枾枿柀柂柅柆柇柈柉柊柋柌柍柎柕柖柗柛柟柡柣柤柦柧柨梹梺梻梼梽梾梿棁棃棄棅棆棇棈棊棌棎棏棐棑棓棔棖棗棙棛棜棝棞棟棡棢棤棥棦棧棨棩棪棫棬棭棯棲棳棴棶棷棸棻棽棾棿椀椂椃椄椆椇椈椉椊椌椏榾榿槀槂槃槄槅槆槇槈槉構槍槏槑槒槓槕槖槗様槙槚槜槝槞槡槢槣槤槥槦槧槨槩槪槫槬槮槯槰槱槳槴槵槶槷槸槹槺槻槼槾樀樁樂樃樄樅樆樇樈樉樋檧檨檪檭檮檯檰檱檲檳檴檵檶檷檸檹檺檻檼檽檾檿櫀櫁櫂櫃櫄櫅櫆櫇櫈櫉櫊櫋櫌櫍櫎櫏櫐櫑櫒櫓櫔櫕櫖櫗櫘櫙櫚櫛櫜櫝櫞櫟櫠櫡櫢櫣櫤櫥櫦櫧櫨櫩殌殎殏殐殑殔殕殗殘殙殜殝殞殟殠殢殣殤殥殦殧殨殩殫殬殭殮殯殰殱殲殶殸殹殺殻殼殽殾毀毃毄毆毇毈毉毊毌毎毐毑毘毚毜毝毞毟毠毢毣毤毥毦毧泙泚泜泝泟泤泦泧泩泬泭泲泴泹泿洀洂洃洅洆洈洉洊洍洏洐洑洓洔洕洖洘洜洝洟洠洡洢洣洤洦洨洩洬洭洯洰洴洶洷洸洺洿浀浂浄浉浌浐浕浖浗浘浛渶渷渹渻渼渽渾渿湀湁湂湅湆湇湈湉湊湋湌湏湐湑湒湕湗湙湚湜湝湞湠湡湢湣湤湥湦湧湨湩湪湬湭湯湰湱湲湳湴湵湶湷湸湹湺湻湼湽満溁溂溄溇溈潃潄潅潈潉潊潌潎潏潐潑潒潓潔潕潖潗潙潚潛潝潟潠潡潣潤潥潧潨潩潪潫潬潯潰潱潳潵潶潷潹潻潽潾潿澀澁澂澃澅澆澇澊澋澏澐澑澒澓澔澕澖澗澘瀫瀬瀭瀮瀯瀰瀱瀲瀳瀴瀶瀷瀸瀺瀻瀼瀽瀾瀿灀灁灂灃灄灅灆灇灈灉灊灋灍灎灐灑灒灓灔灕灖灗灘灙灚灛灜灝灟灠灡灢灣灤灥灦灧灨灩灪灮灱灲灳灴焵焷焸焹焺焻焼焽焾焿煀煁煂煃煄煆煇煈煉煋煍煏煐煑煒煓煔煕煖煗煘煙煚煛煝煟煠煡煢煣煥煩煪煫煬煭煯煰煱煴煵煶煷煹煻煼煾煿熀熁熂熃熅熆爛爜爞爟爠爡爢爣爤爥爦爧爩爫爭爮爯爲爳爴爺爼爾牀牁牂牃牄牅牆牉牊牋牎牏牐牑牓牔牕牗牘牚牜牞牠牣牤牥牨牪牫牬牭牰牱牳牴牶牷牸牻牼牽獉獊獋獌獎獏獑獓獔獕獖獘獙獚獛獜獝獞獟獡獢獣獤獥獦獧獨獩獪獫獮獰獱珋珌珎珒珓珔珕珖珗珘珚珛珜珝珟珡珢珣珤珦珨珪珫珬珮珯珰珱珳珴珵珶珷瑎瑏瑐瑑瑒瑓瑔瑖瑘瑝瑠瑡瑢瑣瑤瑥瑦瑧瑨瑩瑪瑫瑬瑮瑯瑱瑲瑳瑴瑵瑸瑹瑺瓈瓉瓊瓋瓌瓍瓎瓏瓐瓑瓓瓔瓕瓖瓗瓘瓙瓚瓛瓝瓟瓡瓥瓧瓨瓩瓪瓫瓬瓭瓰瓱瓲畝畞畟畠畡畢畣畤畧畨畩畫畬畭畮畯異畱畳畵當畷畺畻畼畽畾疀疁疂疄疅疇瘈瘉瘋瘍瘎瘏瘑瘒瘓瘔瘖瘚瘜瘝瘞瘡瘣瘧瘨瘬瘮瘯瘱瘲瘶瘷瘹瘺瘻瘽癁療癄皜皝皞皟皠皡皢皣皥皦皧皨皩皪皫皬皭皯皰皳皵皶皷皸皹皺皻皼皽皾盀盁盃哀癌肮眬眮眰眱眲眳眴眹眻眽眾眿睂睄睅睆睈睉睊睋睌睍睎睏睒睓睔睕睖睗睘睙睜暴悲卑笨瞼瞾矀矁矂矃矄矅矆矇矈矉矊矋矌矎矏矐矑矒矓矔矕矖矘矙矚矝矞矟矠矡矤病硛硜硞硟硠硡硢硣硤硥硦硧硨硩硯硰硱硲硳硴硵硶硸硹硺硻硽硾硿碀碁碂碃厂磤磥磦磧磩磪磫磭磮磯磰磱磳磵磶磸磹磻磼磽磾磿礀礂礃礄礆礇礈礉礊礋礌搐疮祤祦祩祪祫祬祮祰祱祲祳祴祵祶祹祻祼祽祾祿禂禃禆禇禈禉禋禌禍禎禐禑禒秬秮秱秲秳秴秵秶秷秹秺秼秾秿稁稄稅稇稈稉稊稌稏稐稑稒稓稕稖稘稙稛稜毒穩穪穫穬穭穮穯穱穲穳穵穻穼穽穾窂窅窇窉窊窋窌窎窏窐窓窔窙窚窛窞窡窢罚竴竵競竷竸竻竼竾笀笁笂笅笇笉笌笍笎笐笒笓笖笗笘笚笜笝笟笡笢笣笧笩笭腐箑箒箓箖箘箙箚箛箞箟箠箣箤箥箮箯箰箲箳箵箶箷箹箺箻箼箽箾箿節篂篃範簚簛簜簝簞簠簡簢簣簤簥簨簩簫簬簭簮簯簰簱簲簳簴簵簶簷簹簺簻簼簽簾籂骸粈粊粋粌粍粎粏粐粓粔粖粙粚粛粠粡粣粦粧粨粩粫粬粭粯粰粴粵粶粷粸粺粻猾患痪紑紒紓純紕紖紗紘紙級紛紜紝紞紟紡紣紤紥紦紨紩紪紬紭紮細紱紲紳紴紵紶疾嫉絸絹絺絻絼絽絾絿綀綁綂綃綄綅綆綇綈綉綊綋綌綍綎綏綐綑綒經綔綕綖綗綘線緛緜緝緞緟締緡緢緣緤緥緦緧編緩緪緫緬緭緮緯緰緱緲緳練緵緶緷緸緹緺痉縺縼總績縿繀繂繃繄繅繆繈繉繊繋繌繍繎繏繐繑繒繓織繕繖繗繘繙繚繛繜繝砍佷佸佹佺佽侀備傚傛傜傝傞冧冨冩冪冭冮勪勫勬勭勮勯呬呭呮呯呰呴嗕嗗嗘嗙嗚嗛囦囧囨囩囪囬堜堝堟堢堣堥変夊夋夌夎夐婁婂婃婄婅婇嬩嬪嬫嬬嬭嬮屼屽屾岀岃岄嶄嶅嶆嶇嶈嶉庝庡庢庣庤庨忎忓忔忕忚忛愪愬愭愮愯愰戜戝戞戠戣戦掍掑掓掔掕掗撲撳撴撶撹撻斾斿旀旂旇旈曚曞曟曠曡曢栦栧栨栫栬栭椾楀楁楃楄楅樹樺樻樼樿橀欎欏欐欑欒欓氫氬氭氱氳氶涗涘涙涚涜涢滀滃滄滅滆滈濅濆濇濈濊濋炰炲炴炵炶為熶熷熸熺熻熼犱犲犳犵犺犻剁堕疯奸纮纴纻纼绖绤绬绹缊缐缞缷缹缻缼缽缾缿罀罁罃罆罇罈罉罊罋罌罍罎罏罒罓羳羴羵羶羷羺羻羾翀翂翃翄翆翇翈翉翋翍翏翐翑習翓翖翗翙翚翛翜翝翞翢翣聙聛聜聝聞聟聠聡聢聣聤聥聦聧聨聫聬聭聮聯聰聲聳聴聵聶職聸聹聺聻聼聽脌脕脗脙脛脜脝脟脠脡脢脣脤脥脦脧脨脩脪脫脭脮脰脳脴脵脷脹脺脻脼脽脿膧膩膫膬膭膮膯膰膱膲膴膵"

    public static let mojibakeVocabulary: [Character] = Array(frozenMojibake4096String)

    public static let mojibakeScalarToIndex: [UInt32: UInt64] = {
        var map: [UInt32: UInt64] = [:]
        map.reserveCapacity(4096)
        for (idx, scalar) in frozenMojibake4096String.unicodeScalars.enumerated() {
            map[scalar.value] = UInt64(idx)
        }
        return map
    }()

    /// Frozen 256 single-scalar Emojis (exact match to `spec/emoji_256.txt`, Unicode 6.0-8.0, non-modifier-base).
    public static let frozenEmoji256String: String =
        "🌀🌈🌊🌙🌛🌟🌠🌰🌱🌲🌳🌴🌵🌷🌸🌹🌺🌻🌼🌽🌾🌿🍀🍁🍂🍃🍄🍅🍆🍇🍈🍉🍊🍋🍌🍍🍎🍏🍐🍑🍒🍓🍔🍕🍖🍗🍘🍙🍚🍛🍜🍝🍞🍟🍠🍡🍢🍣🍤🍥🍦🍧🍨🍩🍪🍫🍬🍭🍮🍯🍰🍱🍲🍳🍵🍶🍷🍸🍹🍺🍻🍿🎀🎁🎂🎃🎄🎆🎇🎈🎉🎊🎋🎎🎏🎐🎑🎒🎓🎠🎡🎢🎣🎤🎥🎧🎨🎩🎪🎫🎬🎭🎮🎯🎰🎱🎲🎳🎵🎶🎷🎸🎹🎺🎻🎼🎾🎿🏀🏁🏅🏆🏈🏏🏐🏑🏒🏓🐇🐈🐉🐋🐌🐎🐑🐒🐓🐔🐕🐖🐘🐙🐚🐝🐞🐟🐠🐡🐢🐣🐤🐥🐦🐧🐨🐩🐪🐫🐬🐭🐮🐯🐰🐱🐲🐳🐴🐵🐶🐷🐸🐹🐺🐻🐼🐾👀👑👒👓👕👖👗👜👝👞👟💎💐💓💕💖💗💙💚💛💜💝💡💤💧💨💫💬💭💰📅📌📎📕📖📗📘📙📚📝📦📷🔍🔑🔔🔥🔭🔮😀😁😂😃😄😅😆😇😉😊😋😌😍😎😏😘😚😜😝😸😹😺"

    public static let emojiVocabulary: [UnicodeScalar] = Array(frozenEmoji256String.unicodeScalars)

    private static let emojiScalarToByte: [UInt32: UInt8] = {
        var map: [UInt32: UInt8] = [:]
        map.reserveCapacity(256)
        for (idx, scalar) in emojiVocabulary.enumerated() {
            map[scalar.value] = UInt8(idx)
        }
        return map
    }()

    public static func isEmojiTableScalar(_ value: UInt32) -> Bool {
        emojiScalarToByte[value] != nil
    }

    public static func isEmojiTableCharacter(_ ch: Character) -> Bool {
        guard ch.unicodeScalars.count == 1, let v = ch.unicodeScalars.first?.value else {
            return false
        }
        return emojiScalarToByte[v] != nil
    }

    // MARK: - Byte-Stream Masking (`raw = nonce(12B) || (ctAndTag XOR mask)`)

    public static func packMaskedBytes(_ stream: SaltedBitStream) -> [UInt8] {
        let mask = SaltedCrypto.publicMaskStream(nonce: stream.nonce, byteCount: stream.ciphertextAndTag.count)
        var raw: [UInt8] = []
        raw.reserveCapacity(stream.nonce.count + stream.ciphertextAndTag.count)
        raw.append(contentsOf: stream.nonce)
        for (idx, b) in stream.ciphertextAndTag.enumerated() {
            raw.append(b ^ mask[idx])
        }
        return raw
    }

    public static func unpackMaskedBytes(_ raw: [UInt8]) throws -> SaltedBitStream {
        let minLen = SaltedCrypto.nonceLength + SaltedCrypto.minimumCiphertextLength + SaltedCrypto.tagLength // 36 bytes
        guard raw.count >= minLen else {
            throw WhisperCryptoError.truncatedData
        }
        let ctAndTagLen = raw.count - SaltedCrypto.nonceLength
        let ctLen = ctAndTagLen - SaltedCrypto.tagLength
        guard ctLen >= SaltedCrypto.minimumCiphertextLength, ctLen % SaltedCrypto.blockAlignment == 0 else {
            throw WhisperCryptoError.truncatedData
        }

        let nonce = Data(raw[0..<SaltedCrypto.nonceLength])
        let mask = SaltedCrypto.publicMaskStream(nonce: nonce, byteCount: ctAndTagLen)
        var ctAndTag = Data(capacity: ctAndTagLen)
        for idx in 0..<ctAndTagLen {
            ctAndTag.append(raw[SaltedCrypto.nonceLength + idx] ^ mask[idx])
        }
        return SaltedBitStream(nonce: nonce, ciphertextAndTag: ctAndTag)
    }

    // MARK: - Encode

    public static func encode(stream: SaltedBitStream, style: EncodingStyle) -> String {
        switch style {
        case .hanziDot:
            return HanziCodec.encode(stream: stream, includePrefix: true)

        case .hanziStealth:
            return HanziCodec.encode(stream: stream, includePrefix: false)

        case .mojibake:
            let symbols = SaltedCrypto.packToSymbols(stream, bitsPerSymbol: HanziCodec.bitsPerHanzi)
            var out = "锘\u{FFFD}"
            out.reserveCapacity(symbols.count + 20)
            let nonceBytes = Array(stream.nonce)
            var stepIdx = 0
            var run = 0
            var sepCount = 0
            let kjkSlot = 1 + Int(nonceBytes[10] % 3)
            var nextGap = 3 + Int(nonceBytes[0] % 3)

            for (i, sym) in symbols.enumerated() {
                out.append(mojibakeVocabulary[Int(sym & 0xFFF)])
                run += 1
                if i < symbols.count - 1 && run >= nextGap {
                    if sepCount == kjkSlot {
                        out.append("\u{FFFD}锟斤拷\u{FFFD}\u{FFFD}")
                    } else if ((nonceBytes[stepIdx % nonceBytes.count] >> 3) & 1) == 1 {
                        out.append("\u{FFFD}\u{FFFD}")
                    } else {
                        out.append("\u{FFFD}")
                    }
                    sepCount += 1
                    run = 0
                    stepIdx += 1
                    nextGap = 3 + Int(nonceBytes[stepIdx % nonceBytes.count] % 3)
                }
            }
            out.append("\u{FFFD}")
            if (nonceBytes[nonceBytes.count - 1] & 1) == 1 {
                out.append("\u{FFFD}")
            }
            return out

        case .techToken:
            let raw = packMaskedBytes(stream)
            return encodeTechToken(raw)

        case .emoji:
            let raw = packMaskedBytes(stream)
            var scalars = String.UnicodeScalarView()
            scalars.reserveCapacity(raw.count)
            for b in raw {
                scalars.append(emojiVocabulary[Int(b)])
            }
            return String(scalars)

        case .spokenLife, .spokenTech, .spokenBro:
            // Spoken styles use SpokenStegoCodec (ChaCha20-SIV + TinyChatLM); fallback to hanziStealth if called on v1 stream.
            return HanziCodec.encode(stream: stream, includePrefix: false)
        }
    }

    // MARK: - Unified Auto-Detecting Analyzer

    public static func analyze(_ text: String) -> DisguiseAnalysis {
        var scalars: [UnicodeScalar] = []
        scalars.reserveCapacity(text.unicodeScalars.count)
        for scalar in text.unicodeScalars {
            let v = scalar.value
            if scalar.properties.isWhitespace || v == 0x0A || v == 0x0D || v == 0xFE0F || v == 0x200B || v == 0xFEFF {
                continue
            }
            scalars.append(scalar)
        }

        guard let first = scalars.first else {
            return .notCiphertext
        }

        // 1. Explicit `·` dot-prefixed 4096-Hanzi
        if acceptedDotPrefixScalars.contains(first.value) {
            let body = scalars.dropFirst()
            guard body.count >= HanziCodec.minimumHanziCount else {
                return .explicitInvalid("内容未选中完整（字数过短），请完整选中后再试")
            }
            var symbols: [UInt64] = []
            symbols.reserveCapacity(body.count)
            for s in body {
                guard let idx = HanziCodec.charToIndex[Character(s)] else {
                    return .explicitInvalid("选中区域包含多余字符「\(Character(s))」，请只选中转换后的汉字部分")
                }
                symbols.append(idx)
            }
            do {
                let stream = try SaltedCrypto.unpackFromSymbols(symbols, bitsPerSymbol: HanziCodec.bitsPerHanzi)
                return .explicitCiphertext(stream)
            } catch let err as WhisperCryptoError {
                return .explicitInvalid(err.localizedDescription)
            } catch {
                return .explicitInvalid("内容解析失败：\(error.localizedDescription)")
            }
        }

        // 2. Authentic UTF-8->GBK Mojibake (`锘\u{FFFD}...锟斤拷...\u{FFFD}` or pure mojibake_4096 slice)
        let hasReplacement = scalars.contains(where: { $0.value == replacementScalar })
        let allMojibakeTable = scalars.count >= HanziCodec.minimumHanziCount
            && scalars.allSatisfy({ mojibakeScalarToIndex[$0.value] != nil || mojibakeDecorationScalars.contains($0.value) })

        if hasReplacement || first.value == mojibakeLeadScalar || allMojibakeTable {
            let hasExplicitHeader = scalars.count >= 2
                && scalars[0].value == mojibakeLeadScalar
                && scalars[1].value == replacementScalar

            // Pass A: primary frozen mojibake_4096 vocabulary
            var mojSymbols: [UInt64] = []
            mojSymbols.reserveCapacity(scalars.count)
            var mojStray: UnicodeScalar?
            for s in scalars {
                if mojibakeDecorationScalars.contains(s.value) {
                    continue
                }
                if let idx = mojibakeScalarToIndex[s.value] {
                    mojSymbols.append(idx)
                } else {
                    mojStray = s
                    break
                }
            }

            if mojStray == nil {
                guard mojSymbols.count >= HanziCodec.minimumHanziCount else {
                    return .explicitInvalid("乱码密文未选中完整（字数过短），请完整选中后再试")
                }
                do {
                    let stream = try SaltedCrypto.unpackFromSymbols(mojSymbols, bitsPerSymbol: HanziCodec.bitsPerHanzi)
                    return .explicitCiphertext(stream)
                } catch {
                    return .explicitInvalid("乱码密文未选中完整，请确认首尾字符没有漏选")
                }
            }

            // Pass B: fallback for legacy vocabulary_4096 + U+FFFD mojibake
            var legacySymbols: [UInt64] = []
            legacySymbols.reserveCapacity(scalars.count)
            var legacyAllValid = true
            for s in scalars {
                if s.value == replacementScalar || s.value == mojibakeLeadScalar {
                    continue
                }
                if let idx = HanziCodec.charToIndex[Character(s)] {
                    legacySymbols.append(idx)
                } else {
                    legacyAllValid = false
                    break
                }
            }

            if legacyAllValid {
                guard legacySymbols.count >= HanziCodec.minimumHanziCount else {
                    return .explicitInvalid("乱码密文未选中完整（字数过短），请完整选中后再试")
                }
                do {
                    let stream = try SaltedCrypto.unpackFromSymbols(legacySymbols, bitsPerSymbol: HanziCodec.bitsPerHanzi)
                    return .explicitCiphertext(stream)
                } catch {
                    return .explicitInvalid("乱码密文未选中完整，请确认首尾字符没有漏选")
                }
            }

            if hasExplicitHeader, let stray = mojStray {
                return .explicitInvalid("选中区域包含多余字符「\(Character(stray))」，请只选中乱码密文部分")
            }
            return .notCiphertext
        }

        // 3. Tech Token (`tk_<base62>`)
        if scalars.count >= 4,
           scalars[0].value == 0x74, // 't'
           scalars[1].value == 0x6B, // 'k'
           scalars[2].value == 0x5F, // '_'
           scalars.dropFirst(3).allSatisfy({ $0.value < 128 && base62Lookup[UInt8($0.value)] != nil }) {
            let bodyLen = scalars.count - 3
            if bodyLen < 16 {
                return .notCiphertext
            }
            guard bodyLen >= 50, (bodyLen - 6) % 11 == 0 else {
                return .explicitInvalid("Token 密文未选中完整，请双击整段全选后再试")
            }
            do {
                let bodyAscii = scalars.dropFirst(3).map { UInt8($0.value) }
                let raw = try decodeTechTokenBody(bodyAscii)
                let stream = try unpackMaskedBytes(raw)
                return .explicitCiphertext(stream)
            } catch {
                return .explicitInvalid("Token 密文格式已损坏或未选中完整")
            }
        }

        // 4. Frozen 256-Emoji stream (`raw = nonce(12B) || maskedCtAndTag`, length 36, 44, 52, ...)
        if scalars.count >= 30 && scalars.allSatisfy({ emojiScalarToByte[$0.value] != nil }) {
            guard scalars.count >= 36 && (scalars.count - 28) % 8 == 0 else {
                return .explicitInvalid("表情密文未选中完整，请确认首尾表情没有漏选")
            }
            let raw = scalars.compactMap { emojiScalarToByte[$0.value] }
            do {
                let stream = try unpackMaskedBytes(raw)
                return .explicitCiphertext(stream)
            } catch {
                return .explicitInvalid("表情密文未选中完整，请确认首尾表情没有漏选")
            }
        }

        // 5. Implicit stealth no-dot 4096-Hanzi
        if scalars.count >= HanziCodec.minimumHanziCount {
            var symbols: [UInt64] = []
            symbols.reserveCapacity(scalars.count)
            var allValid = true
            for s in scalars {
                guard let idx = HanziCodec.charToIndex[Character(s)] else {
                    allValid = false
                    break
                }
                symbols.append(idx)
            }
            if allValid,
               let stream = try? SaltedCrypto.unpackFromSymbols(symbols, bitsPerSymbol: HanziCodec.bitsPerHanzi) {
                return .implicitCandidate(stream)
            }
        }

        return .notCiphertext
    }

    // MARK: - Block Base62 Helpers (`8B -> 11 chars`, trailing `4B -> 6 chars`)

    private static func encodeTechToken(_ raw: [UInt8]) -> String {
        precondition(raw.count >= 36 && (raw.count - 4) % 8 == 0, "Raw packet length must equal 8*k + 4")
        let fullBlocks = (raw.count - 4) / 8
        var out: [UInt8] = Array(techTokenPrefix.utf8)
        out.reserveCapacity(3 + fullBlocks * 11 + 6)

        for blockIdx in 0..<fullBlocks {
            let offset = blockIdx * 8
            var value: UInt64 = 0
            for j in 0..<8 {
                value = (value << 8) | UInt64(raw[offset + j])
            }
            appendBase62(value, digitCount: 11, to: &out)
        }

        let tailOffset = fullBlocks * 8
        var tailValue: UInt64 = 0
        for j in 0..<4 {
            tailValue = (tailValue << 8) | UInt64(raw[tailOffset + j])
        }
        appendBase62(tailValue, digitCount: 6, to: &out)
        return String(decoding: out, as: UTF8.self)
    }

    private static func appendBase62(_ value: UInt64, digitCount: Int, to out: inout [UInt8]) {
        var buf = [UInt8](repeating: base62Alphabet[0], count: digitCount)
        var v = value
        for i in stride(from: digitCount - 1, through: 0, by: -1) {
            let rem = Int(v % 62)
            buf[i] = base62Alphabet[rem]
            v /= 62
        }
        out.append(contentsOf: buf)
    }

    private static func decodeTechTokenBody(_ body: [UInt8]) throws -> [UInt8] {
        guard body.count >= 50 && (body.count - 6) % 11 == 0 else {
            throw WhisperCryptoError.truncatedData
        }
        let fullBlocks = (body.count - 6) / 11
        var raw: [UInt8] = []
        raw.reserveCapacity(fullBlocks * 8 + 4)

        for blockIdx in 0..<fullBlocks {
            let start = blockIdx * 11
            var value: UInt64 = 0
            for j in 0..<11 {
                guard let digit = base62Lookup[body[start + j]] else {
                    throw WhisperCryptoError.invalidHeader
                }
                guard value <= (UInt64.max - digit) / 62 else {
                    throw WhisperCryptoError.invalidHeader
                }
                value = value * 62 + digit
            }
            for shift in stride(from: 56, through: 0, by: -8) {
                raw.append(UInt8((value >> shift) & 0xFF))
            }
        }

        let tailStart = fullBlocks * 11
        var tailValue: UInt64 = 0
        for j in 0..<6 {
            guard let digit = base62Lookup[body[tailStart + j]] else {
                throw WhisperCryptoError.invalidHeader
            }
            tailValue = tailValue * 62 + digit
        }
        guard tailValue <= UInt64(UInt32.max) else {
            throw WhisperCryptoError.invalidHeader
        }
        for shift in stride(from: 24, through: 0, by: -8) {
            raw.append(UInt8((tailValue >> shift) & 0xFF))
        }
        return raw
    }
}
