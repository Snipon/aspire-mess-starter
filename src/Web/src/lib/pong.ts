/**
 * Pong's rules as plain functions over a fixed 160 × 90 field (y grows downwards, like the canvas). PongGame.astro
 * scales the field to its canvas, feeds in the player's input and draws the state; everything here is testable in Node.
 */

export const FIELD = { width: 160, height: 90 } as const;
export const PADDLE = { inset: 6, width: 2, height: 18, speed: 110 } as const;
export const BALL = { size: 2, speed: 60, maxSpeed: 150, speedUp: 1.06, maxAngle: Math.PI / 3 } as const;
export const AI_SPEED = 70;
export const WINNING_SCORE = 7;

/** 0 is the player (left), 1 the computer (right). */
export type Side = 0 | 1;

export interface Ball {
  x: number;
  y: number;
  vx: number;
  vy: number;
}

export interface PongState {
  /** Paddle centres (y). */
  left: number;
  right: number;
  ball: Ball;
  score: [number, number];
}

/** Keys give a direction (-1 up, 1 down); a pointer drag gives a target y, which wins when present. */
export interface PlayerInput {
  direction: number;
  target?: number;
}

/** How far from a paddle's centre the ball's centre may be and still hit it. */
const REACH = PADDLE.height / 2 + BALL.size / 2;
const LEFT_FACE = PADDLE.inset + PADDLE.width + BALL.size / 2;
const RIGHT_FACE = FIELD.width - LEFT_FACE;

export function newGame(random = Math.random): PongState {
  return serve({ left: FIELD.height / 2, right: FIELD.height / 2, ball: { x: 0, y: 0, vx: 0, vy: 0 }, score: [0, 0] }, 0, random);
}

/** Puts the ball in the middle, heading towards `towards` at the start speed and a random angle of up to 30°. */
export function serve(state: PongState, towards: Side, random = Math.random): PongState {
  const angle = (random() * 2 - 1) * (Math.PI / 6);
  const direction = towards === 0 ? -1 : 1;
  state.ball = {
    x: FIELD.width / 2,
    y: FIELD.height / 2,
    vx: direction * Math.cos(angle) * BALL.speed,
    vy: Math.sin(angle) * BALL.speed,
  };
  return state;
}

export function winner(state: PongState): Side | undefined {
  if (state.score[0] >= WINNING_SCORE) return 0;
  if (state.score[1] >= WINNING_SCORE) return 1;
  return undefined;
}

/** Advances the game by `dt` seconds; returns the side that scored in this step, if any. */
export function step(state: PongState, dt: number, input: PlayerInput, random = Math.random): Side | undefined {
  const playerTarget = input.target ?? state.left + Math.sign(input.direction) * PADDLE.speed * dt;
  state.left = clampPaddle(moveTowards(state.left, playerTarget, PADDLE.speed * dt));
  const approaching = state.ball.vx > 0;
  state.right = clampPaddle(moveTowards(state.right, approaching ? state.ball.y : FIELD.height / 2, AI_SPEED * dt));

  const ball = state.ball;
  const previous = { x: ball.x, y: ball.y };
  ball.x += ball.vx * dt;
  ball.y += ball.vy * dt;
  bounceOffWalls(ball);

  // Test the crossing of each paddle face rather than an overlap, so a fast ball cannot pass through a paddle.
  if (ball.vx < 0 && previous.x >= LEFT_FACE && ball.x < LEFT_FACE) {
    hitPaddle(ball, previous, LEFT_FACE, state.left, 1);
  } else if (ball.vx > 0 && previous.x <= RIGHT_FACE && ball.x > RIGHT_FACE) {
    hitPaddle(ball, previous, RIGHT_FACE, state.right, -1);
  }

  const scorer: Side | undefined = ball.x < 0 ? 1 : ball.x > FIELD.width ? 0 : undefined;
  if (scorer !== undefined) {
    state.score[scorer]++;
    // The next serve goes to the side that conceded.
    serve(state, scorer === 0 ? 1 : 0, random);
  }
  return scorer;
}

/** The bounce angle off a paddle: straight through its middle, up to BALL.maxAngle at its ends. */
export function bounceAngle(ballY: number, paddleY: number): number {
  return Math.max(-1, Math.min(1, (ballY - paddleY) / REACH)) * BALL.maxAngle;
}

/** The ball's y where its step from `previous` to `next` meets the vertical line at `faceX`. */
export function yAtFace(previous: { x: number; y: number }, next: { x: number; y: number }, faceX: number): number {
  const dx = next.x - previous.x;
  return dx === 0 ? next.y : previous.y + ((faceX - previous.x) / dx) * (next.y - previous.y);
}

function hitPaddle(ball: Ball, previous: { x: number; y: number }, faceX: number, paddleY: number, direction: 1 | -1) {
  const y = yAtFace(previous, ball, faceX);
  if (Math.abs(y - paddleY) > REACH) return;
  const angle = bounceAngle(y, paddleY);
  const speed = Math.min(Math.hypot(ball.vx, ball.vy) * BALL.speedUp, BALL.maxSpeed);
  ball.x = faceX;
  ball.y = y;
  ball.vx = direction * Math.cos(angle) * speed;
  ball.vy = Math.sin(angle) * speed;
}

function bounceOffWalls(ball: Ball) {
  const top = BALL.size / 2;
  const bottom = FIELD.height - BALL.size / 2;
  if (ball.y < top) {
    ball.y = 2 * top - ball.y;
    ball.vy = Math.abs(ball.vy);
  } else if (ball.y > bottom) {
    ball.y = 2 * bottom - ball.y;
    ball.vy = -Math.abs(ball.vy);
  }
}

function moveTowards(value: number, target: number, maxDelta: number) {
  return Math.abs(target - value) <= maxDelta ? target : value + Math.sign(target - value) * maxDelta;
}

function clampPaddle(y: number) {
  return Math.max(PADDLE.height / 2, Math.min(FIELD.height - PADDLE.height / 2, y));
}
