// node --test (npm test): Node strips the TypeScript types of the imported module.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { BALL, FIELD, PADDLE, WINNING_SCORE, bounceAngle, newGame, step, winner, yAtFace } from './pong.ts';

const still = { direction: 0 };
const middle = () => 0.5; // serves straight across

test('bounces straight back off the middle of a paddle and steeper towards its ends', () => {
  assert.equal(bounceAngle(45, 45), 0);
  assert.equal(bounceAngle(100, 45), BALL.maxAngle);
  assert.ok(bounceAngle(40, 45) < 0);
});

test('a fast ball crossing the paddle face within one step still hits it', () => {
  const state = newGame(middle);
  state.ball = { x: 12, y: state.left, vx: -BALL.maxSpeed, vy: 0 };
  step(state, 1 / 10, still, middle); // moves 15 units, past the paddle entirely
  assert.ok(state.ball.vx > 0, 'the ball heads back to the right');
  assert.ok(state.ball.x > 0);
});

test('uses the y where the ball crosses the face, not where the step ends', () => {
  assert.equal(yAtFace({ x: 10, y: 40 }, { x: 0, y: 60 }, 5), 50);
});

test('a ball missing the player scores for the computer and is served back to the player', () => {
  const state = newGame(middle);
  state.left = PADDLE.height / 2; // paddle at the top
  state.ball = { x: 5, y: FIELD.height - 2, vx: -BALL.speed, vy: 0 };
  assert.equal(step(state, 1 / 5, { direction: -1 }, middle), 1);
  assert.deepEqual(state.score, [0, 1]);
  assert.equal(state.ball.x, FIELD.width / 2);
  assert.ok(state.ball.vx < 0);
});

test('bounces off the walls and keeps the paddles on the field', () => {
  const state = newGame(middle);
  state.ball = { x: 80, y: 2, vx: 0, vy: -BALL.speed };
  step(state, 1 / 10, { direction: -1 }, middle);
  assert.ok(state.ball.vy > 0);
  assert.ok(state.ball.y >= BALL.size / 2);
  for (let i = 0; i < 60; i++) step(state, 1 / 30, { direction: -1 }, middle);
  assert.equal(state.left, PADDLE.height / 2);
});

test('the game is won at seven points', () => {
  const state = newGame(middle);
  state.score = [WINNING_SCORE - 1, 3];
  assert.equal(winner(state), undefined);
  state.score[0]++;
  assert.equal(winner(state), 0);
});
