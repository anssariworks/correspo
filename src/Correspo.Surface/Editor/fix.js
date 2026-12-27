// Small help while writing: a capital at the start of a sentence, common slips of the keyboard, and a blue line under likely slips of grammar.
// It only ever looks at the word that was just finished and the few before it. There is no dictionary, nothing runs in the background, and nothing leaves the page.
import { caret, editor, itemOf, paragraphOf } from './dom.js';

let host = null;   // { step, quote }
let help = {};     // { capitals, mistakes, grammar, foreign }
let done = [];     // the last corrections, to know which of them the writer takes back
const left = new Set(); // words the writer wants as they are, in this draft

/* ---------- Words ---------- */

// "wrong right", and nothing here is a word of its own.
const slips = `teh the|hte the|thte the|tehm them|tehn then|tehre there|tehy they|thsi this|htis this|tihs this|thta that|htat that|taht that|thast that|adn and|nad and|anbd and|amd and|ahve have|hvae have|haev have|hvaing having|havign having|hsa has|ahs has|waht what|whta what|hwat what|wich which|whihc which|whcih which|wehn when|whne when|wiht with|wtih with|whith with|witht with|withe with|woudl would|wuold would|wolud would|shoudl should|shuold should|shoud should|coudl could|cuold could|youre you're|yuo you|yoru your|yuor your|ypur your|yoiur your|frmo from|ofr for|fpr for|abotu about|abuot about|aobut about|baout about|becuase because|becasue because|beacuse because|becouse because|becaus because|bcause because|jsut just|juts just|knwo know|konw know|nkow know|knwon known|liek like|lkie like|litte little|littel little|mroe more|moer more|mkae make|amke make|makign making|mnay many|nto not|onyl only|olny only|onlt only|ohter other|otehr other|otehrs others|oter other|poeple people|peopel people|pepole people|plase please|plesae please|pelase please|pleae please|plaese please|sould should|soem some|smoe some|somethign something|somehting something|stiull still|thier their|thnaks thanks|thansk thanks|thakns thanks|thnks thanks|thanx thanks|thnak thank|thikn think|thnik think|htink think|htikn think|todya today|tommorow tomorrow|tommorrow tomorrow|tomorow tomorrow|tomorrrow tomorrow|yesteday yesterday|yesterady yesterday|tonigh tonight|untill until|unitl until|usign using|usualy usually|vrey very|veyr very|wnat want|watn want|wnated wanted|werre were|whever whenever|wihtout without|withing within|wokr work|wrok work|wokring working|workign working|writting writing|writen written|alot a lot|accomodate accommodate|accomodation accommodation|accross across|acheive achieve|acheived achieved|acknowlege acknowledge|adress address|adresses addresses|agian again|agressive aggressive|allready already|alraedy already|alredy already|allways always|alwasy always|alwyas always|amoung among|anual annual|apparantly apparently|aparent apparent|appearence appearance|aproximately approximately|approximatly approximately|arguement argument|assistence assistance|attachement attachment|attachements attachments|attatched attached|attatchment attachment|attched attached|avaiable available|availabe available|availble available|avialable available|availible available|befoer before|beofre before|begining beginning|beleive believe|belive believe|benifit benefit|benificial beneficial|buisness business|bussiness business|busines business|calender calendar|cancelation cancellation|catagory category|cheif chief|collegue colleague|collegues colleagues|coleague colleague|comming coming|commitee committee|comittee committee|commited committed|comunicate communicate|comunication communication|compleatly completely|completly completely|confrim confirm|confimr confirm|confrimed confirmed|conveniant convenient|corporat corporate|correspondance correspondence|curently currently|currenlty currently|definate definite|definately definitely|definitly definitely|definetly definitely|desgin design|desicion decision|develope develop|developement development|didnt didn't|diffrent different|differnt different|dificult difficult|disapear disappear|disapointed disappointed|discusion discussion|doesnt doesn't|documnet document|docuemnt document|docuemnts documents|dosen't doesn't|effecient efficient|eligable eligible|embarass embarrass|emial email|emials emails|enviroment environment|equiptment equipment|especialy especially|exellent excellent|excelent excellent|existance existence|expereince experience|experiance experience|explaination explanation|familar familiar|feburary February|finaly finally|finacial financial|financal financial|foward forward|forwrad forward|foriegn foreign|freind friend|freinds friends|futher further|garantee guarantee|guarentee guarantee|goverment government|gaurd guard|happend happened|happenning happening|hasnt hasn't|havent haven't|hadnt hadn't|heigth height|hesistate hesitate|immediatly immediately|immediatley immediately|imediately immediately|importent important|improtant important|imporant important|incldue include|inclduing including|independant independent|infomation information|informaiton information|informtion information|inofrmation information|intrested interested|isnt isn't|arent aren't|wasnt wasn't|werent weren't|couldnt couldn't|shouldnt shouldn't|wouldnt wouldn't|knowlege knowledge|langauge language|liason liaison|lisence licence|maintainance maintenance|maintenence maintenance|managment management|meetign meeting|meeitng meeting|metting meeting|mispell misspell|neccessary necessary|necesary necessary|necessery necessary|noticable noticeable|occassion occasion|occasionaly occasionally|occured occurred|occurence occurrence|occuring occurring|oppertunity opportunity|oportunity opportunity|oppurtunity opportunity|orginal original|origional original|paticular particular|particulary particularly|performence performance|perhasp perhaps|permenant permanent|persistant persistent|posible possible|possable possible|potental potential|preceeding preceding|prefered preferred|preferrable preferable|prepartion preparation|presentaion presentation|presentaton presentation|previuos previous|privelege privilege|priviledge privilege|probelm problem|probelms problems|probaly probably|probablly probably|proccess process|procede proceed|proffesional professional|profesional professional|professionel professional|projcet project|pronounciation pronunciation|proposel proposal|publically publicly|purchace purchase|quater quarter|questoin question|questionaire questionnaire|quotaion quotation|realy really|reccomend recommend|recomend recommend|recommed recommend|reccommend recommend|recomendation recommendation|recieve receive|recieved received|recieving receiving|receieve receive|reciept receipt|refered referred|refering referring|referance reference|reffer refer|regrads regards|regads regards|reagrds regards|ragards regards|relevent relevant|religous religious|rember remember|remeber remember|repsonse response|reponse response|responsability responsibility|responsibilty responsibility|restaraunt restaurant|reveiw review|reviwe review|scedule schedule|schedual schedule|shedule schedule|seperate separate|seperately separately|seperated separated|sincerly sincerely|sincerley sincerely|speach speech|stategy strategy|startegy strategy|strenght strength|succesful successful|succesfully successfully|successfull successful|sucess success|sucessful successful|sugestion suggestion|suggestoin suggestion|suport support|supprot support|suprise surprise|suprised surprised|sustainabilty sustainability|temperture temperature|temporarly temporarily|thats that's|theres there's|theyre they're|therfore therefore|togehter together|togther together|transfered transferred|transfering transferring|truely truly|unfortunatly unfortunately|unfortunatley unfortunately|unfortunetly unfortunately|updaet update|udpate update|udpated updated|upate update|usefull useful|useing using|vaccum vacuum|varient variant|vehical vehicle|visable visible|wheather whether|whats what's|whos who's|wierd weird|wont won't|cant can't|dont don't|im I'm|ive I've|youve you've|weve we've|theyve they've|youll you'll|theyll they'll`;
// Words that are at home in another language of these letters, so they are left alone where the PC is set up for one.
const abroad = new Set('im ive dont wont cant whats thats i fo ahs amd'.split(' '));
const proper = new Map('monday tuesday wednesday thursday friday saturday sunday january february september october november december'.split(' ').map(w => [w, w[0].toUpperCase() + w.slice(1)]));
let known = null;
/** Built when the first word is finished, so a draft that is only opened costs nothing. */
const table = () => known ??= new Map(slips.split('|').map(p => { const at = p.indexOf(' '); return [p.slice(0, at), p.slice(at + 1)]; }));

const upper = text => text === text.toLocaleUpperCase() && text !== text.toLocaleLowerCase(), first = text => text[0].toLocaleUpperCase() + text.slice(1);
const like = (word, right) => word.length > 1 && upper(word) ? right.toLocaleUpperCase() : word[0] !== word[0].toLocaleLowerCase() ? first(right) : right;

/** The word as it was probably meant. */
function meant(word, starts) {
  const low = word.toLowerCase().replaceAll('’', "'"), ours = !(help.foreign && abroad.has(low));
  let now = word;
  // Two or three capitals are usually an abbreviation.
  if (help.mistakes && ours && !(upper(word) && word.length < 4) && table().has(low)) now = like(word, table().get(low));
  if (help.capitals) {
    if (/^i('(m|ll|ve|d))?$/.test(low) && ours && word[0] === 'i') now = 'I' + word.slice(1);
    else if (proper.has(low) && word === low) now = proper.get(low);
    else if (/^\p{Lu}{2}\p{Ll}{2,}$/u.test(now)) now = now[0] + now[1].toLowerCase() + now.slice(2);
    if (now === now.toLocaleLowerCase() && starts()) now = first(now);
  }
  return now;
}

const short = /(?:^|[\s(])(?:\p{L}|e\.g|i\.e|a\.m|p\.m|etc|vs|approx|incl|excl|no|nos|nr|mr|mrs|ms|dr|prof|st|ave|inc|ltd|llc|co|corp|dept|est|ext|fig|figs|p|pp|para|ref|tel|fax|min|max|avg|vol|cf|al|jan|feb|mar|apr|jun|jul|aug|sep|sept|oct|nov|dec|mon|tue|wed|thu|fri|sat|sun)\.$/iu;
/** Whether a sentence begins at this place. */
function begins(p, node, from) {
  const beside = from === 0 ? before(node) : null;
  if (beside?.tagName === 'BR') return true;
  const line = document.createRange();
  line.setStart(p, 0); line.setEnd(node, from);
  const so = line.toString().replace(/["'“‘«(\[{]+$/, '');
  if (!so.trim()) {
    // Who writes a list in small letters does so on purpose.
    const li = itemOf(node), other = li?.previousElementSibling?.textContent.trim();
    return !(li && other && /^\p{Ll}/u.test(other));
  }
  const sentence = /([.!?؟…]+)["'”’)\]]*\s+$/u.exec(so);
  if (!sentence || /…|\.\./.test(sentence[1])) return false;
  const words = so.slice(0, sentence.index + 1);
  return !(sentence[1] === '.' && (short.test(words) || /^\s*\d+\.$/.test(words)));
}
/** What stands directly before a text in its paragraph. */
function before(node) {
  let n = node;
  while (n !== editor && !n.previousSibling) { n = n.parentNode; if (n === editor || /^(DIV|P|LI|TD|TH|H\d|BLOCKQUOTE)$/.test(n.tagName)) return null; }
  for (n = n.previousSibling; n?.lastChild;) n = n.lastChild;
  return n;
}

/** The words of others, addresses and signatures are never touched. */
function own(node) {
  const p = paragraphOf(node), holder = node.parentElement;
  if (!p || p.tagName === 'PRE' || holder.closest('a[href], code, pre, [data-signature], [contenteditable="false"]')) return null;
  const quote = editor.querySelector(host.quote);
  return quote && (quote.contains(p) || quote.compareDocumentPosition(p) & Node.DOCUMENT_POSITION_FOLLOWING) ? null : p;
}

/**
 * Called when a word is finished: after a space, or before a new line begins.
 * @param line The word ends with its line, and the caret still stands right behind it.
 */
export function ended(line = false) {
  if (!(help.capitals || help.mistakes || help.grammar)) return;
  const s = getSelection(), node = s.anchorNode, at = s.anchorOffset;
  if (!s.isCollapsed || node?.nodeType !== 3 || !editor.contains(node) || /\S/.test(node.data[at] ?? ' ')) return;
  const text = node.data, to = line ? at : at - 1;
  let from = to;
  while (from > 0 && !/\s/.test(text[from - 1])) from--;
  const raw = text.slice(from, to), open = /^["'“‘«(\[{]*/.exec(raw)[0].length, shut = /[)\]}"'”’»,;:.!?…]*$/.exec(raw.slice(open))[0].length;
  const start = from + open;
  let word = raw.slice(open, raw.length - shut);
  // Only plain words. Addresses, numbers, file names and names such as iPhone are as they should be.
  if (!word || word.length > 40 || !/^[\p{Script=Latin}\p{M}'’-]+$/u.test(word)) return;
  if (from === 0) { const beside = before(node); if (beside && beside.tagName !== 'BR' && /\S$/.test(beside.textContent)) return; } // the end of a word that began in another style
  const p = own(node);
  if (!p) return;
  const now = left.has(word) ? word : meant(word, () => begins(p, node, start));
  if (now !== word) {
    host.step(() => node.replaceData(start, word.length, now));
    if (line) caret(node, start + now.length + shut);
    done.push({ node, start, word, now });
    if (done.length > 30) done.shift();
    word = now;
  }
  if (help.grammar) look(node, start + word.length, line ? '\n' : text.slice(to - shut, to));
}
/** After an undo: a correction that was taken back is not made again. */
export function undone() {
  done = done.filter(d => { const back = d.node.data.slice(d.start, d.start + d.word.length) === d.word && !d.node.data.startsWith(d.now, d.start); if (back) left.add(d.word); return !back; });
}

/* ---------- Grammar ---------- */

// Each rule names the part to mark as x. They are read against the end of what was just written, and only point something out: the writer decides.
const doing = { hear: 'hearing', see: 'seeing', meet: 'meeting', receive: 'receiving', speak: 'speaking', discuss: 'discussing', get: 'getting', have: 'having' };
const plainForm = { worked: 'work', received: 'receive', happened: 'happen', agreed: 'agree', changed: 'change', wanted: 'want', needed: 'need', called: 'call', asked: 'ask', got: 'get', sent: 'send', went: 'go', had: 'have', saw: 'see', came: 'come', found: 'find', made: 'make', took: 'take', gave: 'give', wrote: 'write', knew: 'know', said: 'say', thought: 'think' };
const twice = /^(that|had|very|so|no|ha|bye|really|many|long|blah|now|there|well|please|knock)$/i, letterA = /^(is|or|and|of|in|on|at|as|are|if|it|am|even|also|a|an)$/i;
/** Whether a word begins with the sound of a vowel. */
const vowel = w => /^(hour|honest|honou?r|heir)/i.test(w) || /^[aeiou]/i.test(w) && !/^(eu|ew|ukr|unan|uni(?![ndm])|u[bcfghjkqrst][aeiou]|one(?!r)|once)/i.test(w);
const rules = [
  [/(?<![\p{L}'’-])(?<x>(?<w>\p{L}+)\s+\k<w>)$/iu, g => twice.test(g.w) ? null : g.w],
  [/(?<![\p{L}'’.-])(?<x>(?<a>an?)\s+(?<w>\p{L}{2,}))$/iu, g => letterA.test(g.w) || g.w !== g.w.toLowerCase() || /^an$/i.test(g.a) && /^(hist|hotel|hab|hero|herb)/i.test(g.w) || vowel(g.w) === /^an$/i.test(g.a) ? null : (vowel(g.w) ? 'an ' : 'a ') + g.w],
  [/\b(?:could|should|would|must|might)(?:n['’]t| not)? (?<x>of) (?!course\b)\p{L}+$/iu, () => 'have'],
  [/\b(?:more|less|rather|other|longer|fewer|greater|larger|smaller|higher|lower|faster|cheaper) (?<x>then) \p{L}+$/iu, () => 'than'],
  [/\b(?<x>your) (?:welcome[.!,)\n]|not$|already$|going to$)/i, () => "you're"],
  [/\b(?<x>its) (?:a|an|the|been|not|going|ok|okay|because|my|our|your|this|that|there)$/i, () => "it's"],
  [/\b(?<x>it['’]s) own$/i, () => 'its'],
  [/\b(?:we|you|they) (?<x>was)$/i, () => 'were'],
  [/(?:^|[.!?,] |\b(?:and|but|because|if|that) )(?:I|we|you|they) (?<x>has)$/i, () => 'have'],
  [/(?:^|[.!?] |\b(?:and|but|because) )(?:he|she|it) (?<x>have|don['’]t|are)$/i, g => ({ h: 'has', d: "doesn't", a: 'is' })[g.x[0].toLowerCase()]],
  [/\bI (?<x>is)$/, () => 'am'],
  [/\bthere (?<x>is) (?:many|several|two|three|four|five)$/i, () => 'are'],
  [/\b(?<x>this) (?:things|people|days|items|photos|emails)$/i, () => 'these'],
  [/\b(?<x>(?<w>information|advice|equipment|furniture|feedback|software|homework|knowledge|luggage)s)$/i, g => g.w],
  [/\b(?:please|kindly|you|will) (?<x>advice)$/i, () => 'advise'],
  [/\b(?:the|your|any|some|my|his|her|our|their|of|for) (?<x>advise)$/i, () => 'advice'],
  [/\bforward to (?<x>hear|see|meet|receive|speak|discuss|get|have)$/i, g => doing[g.x.toLowerCase()]],
  [/\b(?<x>discuss about)$/i, () => 'discuss'],
  [/\bin the (?<x>mean time)$/i, () => 'meantime'],
  [/\b(?:to|will|would|might|could|can|not|don['’]t|can['’]t) (?<x>loose)$/i, () => 'lose'],
  [/\b(?:the|any|no|adverse|negative|positive|big|great) (?<x>affect)$/i, () => 'effect'],
  [/\b(?:didn['’]t|did not) (?<x>\p{L}+)$/iu, g => plainForm[g.x.toLowerCase()] ?? null],
  [/\b(?<x>more (?<w>better|easier|faster|bigger|cheaper|higher|lower|simpler))$/i, g => g.w],
  [/\b(?<x>there) own$/i, () => 'their'],
  [/\b(?<x>their) (?:is|are|was|were)$/i, () => 'there'],
  [/\b(?:am|is|are|was|were|be|['’]m|['’]re) (?<x>suppose) to$/i, () => 'supposed'],
].map(([find, put]) => [new RegExp(find.source, find.flags + 'd'), put]);

const marks = globalThis.Highlight && CSS.highlights ? new Highlight() : null;
if (marks) CSS.highlights.set('slip', marks);
let found = []; // { range, text, put, all, lead }: the marked words, what they should be, and the whole of what the rule read with the place of the words in it
const spaced = text => text.replaceAll('\u00a0', ' ');
const read = f => { const { startContainer: n, startOffset: at } = f.range; return n.nodeType === 3 && n === f.range.endContainer && f.range.toString() === f.text && spaced(n.data.slice(at - f.lead, at - f.lead + f.all.length)) === f.all; };
const drop = f => { marks.delete(f.range); return false; };
/** A mark lives as long as the words it was made for. */
export function check() { if (found.length) found = found.filter(f => f.range.startContainer.isConnected && read(f) || drop(f)); }

function look(node, to, after) {
  if (!marks) return;
  const from = Math.max(0, to - 60), tail = spaced(node.data.slice(from, to));
  for (const [find, put] of rules) {
    const m = find.exec(tail) ?? (after ? find.exec(tail + after) : null);
    if (!m) continue;
    const [begin, end] = m.indices.groups.x, text = m.groups.x, right = put(m.groups);
    if (!right || left.has('~' + m[0].toLowerCase()) || found.some(f => f.range.startContainer === node && f.range.startOffset === from + begin && read(f))) continue;
    const range = document.createRange();
    range.setStart(node, from + begin); range.setEnd(node, from + end);
    marks.add(range);
    found.push({ range, text: range.toString(), put: like(text, right), all: tail.slice(m.index), lead: begin - m.index });
  }
}
/** The marked words at the caret, for the menu. */
export function at() {
  check();
  const r = getSelection().rangeCount ? getSelection().getRangeAt(0) : null;
  return r && found.find(f => f.range.startContainer === r.startContainer && f.range.startOffset <= r.startOffset && f.range.endOffset >= r.endOffset) || null;
}
/** Takes the proposal, or leaves the words as they are from now on. */
export function settle(slip, take) {
  const { startContainer: node, startOffset: from } = slip.range;
  found = found.filter(f => f !== slip || drop(f));
  if (!take) { left.add('~' + slip.all.toLowerCase()); return; }
  host.step(() => node.replaceData(from, slip.text.length, slip.put));
  caret(node, from + slip.put.length);
}

export function start(given) { host = given; }
/** What the writer wants help with. */
export function wants(next) { help = next ?? {}; if (!help.grammar) { found.forEach(drop); found = []; } }
export function reset(next) { found.forEach(f => marks?.delete(f.range)); found = []; done = []; left.clear(); wants(next); }
