package com.solartweaks.engine;

/**
 * Mojang's session server keeps one pending serverId per account: a second join replaces the
 * first, and the first server's hasJoined check then fails (its login answers 401). Clientmetics
 * and ClientTag each sign in with a join, so both hold this lock from the join until their login
 * has been checked.
 */
final class SessionJoins {
    static final Object LOCK = new Object();

    private SessionJoins() {}
}
