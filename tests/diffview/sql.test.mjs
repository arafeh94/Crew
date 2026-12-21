// A .sql file's suggestions from its database (src/Crew.App/DiffView/src/sql.js). Run: node --test tests/diffview
import test from 'node:test';
import assert from 'node:assert/strict';
import { tablesIn, placeBefore, aliasFor, statementAt, suggestSql } from '../../src/Crew.App/DiffView/src/sql.js';

const schema = {
  tables: [
    { name: 'users', schema: 'public', columns: ['id', 'email', 'name'] },
    { name: 'orders', schema: 'public', columns: ['id', 'user_id', 'total'] },
    { name: 'order_items', schema: 'public', columns: ['id', 'order_id', 'sku'] },
  ],
  keys: [
    { table: 'orders', column: 'user_id', refTable: 'users', refColumn: 'id' },
    { table: 'order_items', column: 'order_id', refTable: 'orders', refColumn: 'id' },
  ],
};
const at = (sql) => suggestSql(sql.replace('|', ''), sql.indexOf('|'), schema);
const labels = (r) => r.items.map((i) => i.label);

test('the tables a statement names, with their aliases', () => {
  const found = tablesIn('SELECT * FROM public.users AS u JOIN "orders" o ON o.user_id = u.id WHERE x');
  assert.deepEqual(found.map((t) => [t.schema, t.table, t.alias]), [['public', 'users', 'u'], ['', 'orders', 'o']]);
  assert.deepEqual(tablesIn('select * from users where id = 1').map((t) => t.alias), ['']);
  assert.deepEqual(tablesIn('select * from users u, orders o').map((t) => [t.table, t.alias]), [['users', 'u'], ['orders', 'o']]);
});

test('what the caret follows', () => {
  assert.equal(placeBefore('SELECT * FROM ').kind, 'table');
  assert.equal(placeBefore('SELECT * FROM us').typed, 'us');
  assert.equal(placeBefore('select * from users u join ').kind, 'join');
  assert.deepEqual(placeBefore('select u.em'), { kind: 'member', object: 'u', typed: 'em' });
  assert.equal(placeBefore('select * from a join b on ').kind, 'on');
  assert.equal(placeBefore('select * from a where ').kind, 'any');
});

test('a short alias: initials, never an SQL word nor one used', () => {
  assert.equal(aliasFor('order_items', new Set()), 'oi');
  assert.equal(aliasFor('orders', new Set(['o'])), 'o2'); // 'or' is an SQL word
  assert.notEqual(aliasFor('order_notes', new Set()), 'on');
  assert.equal(aliasFor('UserRoles', new Set()), 'ur');
});

test('the statement around the caret', () => {
  assert.deepEqual(statementAt('a; select 1; b', 5), { text: ' select 1', offset: 3 });
});

test('after FROM: the database tables', () => {
  assert.deepEqual(labels(at('SELECT * FROM |')), ['users', 'orders', 'order_items']);
});

test("after an alias's dot: that table's columns", () => {
  const r = at('SELECT u.| FROM users u');
  assert.deepEqual(labels(r), ['id', 'email', 'name']);
  assert.equal(r.items[0].detail, 'users (u)');
});

test('after JOIN: whole joins from the foreign keys, both ways, then the tables', () => {
  const r = at('SELECT * FROM orders o JOIN |');
  const joins = r.items.filter((i) => i.kind === 'snippet').map((i) => i.label);
  assert.deepEqual(joins, ['users u ON u.id = o.user_id', 'order_items oi ON oi.order_id = o.id']);
  assert.equal(r.items.find((i) => i.kind === 'snippet').filterText, 'users');
  assert.ok(labels(r).includes('order_items'));
});

test('after ON: the condition from a key between the joined table and an earlier one', () => {
  const r = at('SELECT * FROM users u JOIN orders o ON |');
  assert.equal(r.items[0].label, 'o.user_id = u.id');
});

test("elsewhere: the statement's columns and aliases", () => {
  const r = at('SELECT em| FROM users u');
  assert.ok(labels(r).includes('email'));
  assert.ok(labels(r).includes('u'));
});

test('right after JOIN content: the ON that links it to user, from the foreign key', () => {
  const s2 = {
    tables: [{ name: 'user', schema: '', columns: ['id', 'name'] }, { name: 'content', schema: '', columns: ['id', 'user_id', 'body'] }],
    keys: [{ table: 'content', column: 'user_id', refTable: 'user', refColumn: 'id' }],
  };
  const r = suggestSql('Select * from user inner join content ', 38, s2);
  assert.equal(r.kind, 'joined');
  assert.deepEqual(r.items.map((i) => i.label), ['ON content.user_id = user.id']);
  const aliased = suggestSql('select * from user u join content c o', 38, s2);
  assert.deepEqual(aliased.items.map((i) => i.label), ['ON c.user_id = u.id']);
  assert.deepEqual(suggestSql('select * from ', 14, s2).items.map((i) => i.label), ['user', 'content']);
});

test('no schema: nothing', () => {
  assert.deepEqual(suggestSql('select * from ', 14, null).items, []);
});
