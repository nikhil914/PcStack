package dev.deskpanel.protocol

object Hosts {
    /** Addresses to try when pairing: the agent's ordered IPs first, then its host names, without unusable ones. */
    fun candidates(lanIps: List<String>, hostnames: List<String>): List<String> =
        (lanIps + hostnames)
            .map { it.trim() }
            .filter { it.isNotEmpty() && usable(it) }
            .distinct()

    /** IPv6 link-local addresses need an interface scope that URLs cannot carry, so they are skipped. */
    fun usable(host: String): Boolean {
        val bare = host.removePrefix("[").removeSuffix("]").substringBefore('%').lowercase()
        return !bare.startsWith("fe80:") && bare != "0.0.0.0" && bare.isNotEmpty()
    }

    /** Host part for a URL: IPv6 literals go in brackets, zone ids are dropped. */
    fun forUrl(host: String): String {
        val bare = host.removePrefix("[").removeSuffix("]").substringBefore('%')
        return if (bare.contains(':')) "[$bare]" else bare
    }

    fun baseUrl(host: String, port: Int): String = "https://${forUrl(host)}:$port"
}
