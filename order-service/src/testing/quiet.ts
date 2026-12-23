// Import this first in a test that drives the real app: the logger reads its level when it is created.
process.env.LOG_LEVEL ??= "silent";
