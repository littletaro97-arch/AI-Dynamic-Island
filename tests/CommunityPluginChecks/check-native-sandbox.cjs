const path = require('path');
const imported = require(path.join(process.argv[2], '@nyariv/sandboxjs/dist/cjs/Sandbox.js'));
const Sandbox = imported.default || imported;
const sandbox = new Sandbox();
const payload = { content: { '@component': 'Group', props: { content: ['Codex 31%'], style: { color: 'inherit' } } } };
const guard = value => value && typeof value === 'object' ? new Proxy(value, {
  get(target, key) { return guard(Reflect.get(target, key)); },
  set() { throw new Error('state_unsafe_mutation fixture'); }
}) : value;
let rejected = false;
try { sandbox.compile("return island?.content || '';", true)({ island: guard(payload) }).run(); }
catch (e) { rejected = String(e).includes('state_unsafe_mutation'); }
if (!rejected) throw new Error('Original proxy mutation was not reproduced.');
console.log('PASS real sandbox reproduces nested reactive scope mutation');
const result = sandbox.compile("try { return JSON.parse(island || '{}').content || ''; } catch (error) { return ''; }", true)({ island: JSON.stringify(payload) }).run();
if (JSON.stringify(result) !== JSON.stringify(payload.content)) throw new Error('Scalar transport changed component payload.');
console.log('PASS real sandbox parses scalar transport without mutating a reactive scope');
const empty = sandbox.compile("try { return JSON.parse(island || '{}').content || ''; } catch (error) { return ''; }", true)({ island: '' }).run();
if (empty !== '') throw new Error('Initial empty state failed.');
console.log('PASS initial unpopulated remote state is empty');

const uninitialized = sandbox.compile("try { return JSON.parse(island || '{}').content || ''; } catch (error) { return ''; }", true)({}).run();
if (uninitialized !== '') throw new Error('Missing remote scope failed.');
console.log('PASS absent initial remote scope is empty without a ReferenceError');
