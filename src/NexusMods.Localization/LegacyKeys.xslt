<?xml version="1.0" encoding="utf-8"?>
<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
    <xsl:output method="xml" encoding="utf-8" />
    <xsl:template match="/root">
        <root>
            <xsl:copy-of select="resheader" />
            <xsl:for-each select="data">
                <data name="{@name}" xml:space="preserve"><xsl:apply-templates select="value" /></data>
            </xsl:for-each>
            <xsl:for-each select="data[starts-with(comment,'Original key: ')]">
                <data name="{substring-before(concat(substring-after(comment,'Original key: '),'&#10;'),'&#10;')}" xml:space="preserve"><xsl:apply-templates select="value" /></data>
            </xsl:for-each>
        </root>
    </xsl:template>
    <xsl:template match="value">
        <value><xsl:call-template name="line" /></value>
    </xsl:template>
    <!-- ResGen keeps literal CRLF when building on Windows. Use a numeric LF
         for each newline so translations are byte-for-byte portable. -->
    <xsl:template name="line">
        <xsl:param name="text" select="." />
        <xsl:choose>
            <xsl:when test="contains($text,'&#10;')">
                <xsl:value-of select="substring-before($text,'&#10;')" />
                <xsl:text disable-output-escaping="yes">&amp;#10;</xsl:text>
                <xsl:call-template name="line">
                    <xsl:with-param name="text" select="substring-after($text,'&#10;')" />
                </xsl:call-template>
            </xsl:when>
            <xsl:otherwise><xsl:value-of select="$text" /></xsl:otherwise>
        </xsl:choose>
    </xsl:template>
</xsl:stylesheet>
